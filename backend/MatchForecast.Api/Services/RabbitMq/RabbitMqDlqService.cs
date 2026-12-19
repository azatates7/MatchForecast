using System.Text;
using MatchForecast.Api.Services.Kafka;
using MatchForecast.Api.Services.Messaging;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.RabbitMq;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace MatchForecast.Api.Services.RabbitMq;

/*
 * Yönetim paneli için RabbitMQ DLQ okuma ve yeniden işleme (KafkaDlqService'in karşılığı; panel aynı ekranı kullanır).
 *
 * Okuma: DLQ kuyruğundaki mesajlar ayrı bir kanalda onaylanmadan (BasicGet, autoAck=false) alınır ve kanal kapatılınca hepsi kuyruğa geri döner; okuma hiçbir mesajı silmez.
 * Kuyruk FIFO olduğu için en eski MaxMessages kadar mesaj okunur (Kafka'daki gibi en yeniler değil); daha fazlası varsa Truncated=true.
 * Kayıt kimliği: tüketicinin DLQ'ya taşırken eklediği dlq-id başlığı (panelde offset, partition 0).
 *
 * Yeniden işleme: mesaj olduğu gibi (gövde ve başlıklar; error ve dlq-id hariç, replayed-from eklenir) ana kuyruğa yazılır ve DLQ'dan onaylanarak silinir. Tekrar başarısız olursa tüketici onu yeni kimlikle yeniden DLQ'ya taşır.
 * Silme: RabbitMQ tek mesajı silebilir; "sil" kaydı kalıcı olarak kaldırır (Kafka'daki gibi gizleme değil). "Tümünü sil" kuyruğu boşaltır (purge).
 */
public sealed class RabbitMqDlqService(
    RabbitMqConnection rabbit,
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqDlqService> logger) : IDlqService
{
    public const string Broker = "RabbitMQ";

    private RabbitMqOptions Opt => options.Value;

    public async Task<KafkaDlqReportResponse> GetReportAsync(CancellationToken cancellationToken)
    {
        if (!Opt.Enabled)
            return new KafkaDlqReportResponse(false, Opt.DlqQueue, 0, 0, false, [], Broker);

        await using var channel = await rabbit.CreateChannelAsync(false, cancellationToken);
        var total = (int)await channel.MessageCountAsync(Opt.DlqQueue, cancellationToken);
        var messages = new List<KafkaDlqMessageResponse>();
        for (var i = 0; i < Math.Min(total, KafkaDlqService.MaxMessages); i++)
        {
            if (await channel.BasicGetAsync(Opt.DlqQueue, false, cancellationToken) is not { } result)
                break;

            messages.Add(ToResponse(Encoding.UTF8.GetString(result.Body.Span), result.BasicProperties.Headers, result.BasicProperties.Timestamp));
        }

        // Onaylanmayan mesajlar kanal kapanınca kuyruğa geri döner.
        await channel.CloseAsync(cancellationToken);

        // Yeniden işlenen kayıt DLQ'dan silindiği için listede kalan her kayıt bekliyor sayılır.
        return new KafkaDlqReportResponse(true, Opt.DlqQueue, total, total, total > messages.Count,
            messages.OrderByDescending(m => m.Timestamp).ToList(), Broker);
    }

    public async Task<KafkaDlqReplayResponse> ReplayAsync(int partition, long offset, CancellationToken cancellationToken)
    {
        EnsureEnabled();
        var replayed = false;
        var found = await WithMessageAsync(offset, async (body, headers) =>
        {
            replayed = await TryReplayAsync(body, headers, cancellationToken);

            return replayed;
        }, cancellationToken);
        if (!found)
            throw new ForecastException(Lang.T("Kayıt bulunamadı; silinmiş ya da yeniden işlenmiş olabilir.", "Message not found; it may have been deleted or reprocessed."),
                StatusCodes.Status404NotFound);

        return replayed ? new KafkaDlqReplayResponse(1, 0, 0) : new KafkaDlqReplayResponse(0, 0, 1);
    }

    // Kuyruktaki tüm kayıtlar sırayla ana kuyruğa geri gönderilir; gönderilemeyen DLQ'da kalır.
    public async Task<KafkaDlqReplayResponse> ReplayAllAsync(CancellationToken cancellationToken)
    {
        EnsureEnabled();
        await using var channel = await rabbit.CreateChannelAsync(false, cancellationToken);
        var total = (int)await channel.MessageCountAsync(Opt.DlqQueue, cancellationToken);
        int replayed = 0, failed = 0;
        for (var i = 0; i < total; i++)
        {
            if (await channel.BasicGetAsync(Opt.DlqQueue, false, cancellationToken) is not { } result)
                break;

            if (await TryReplayAsync(Encoding.UTF8.GetString(result.Body.Span), result.BasicProperties.Headers, cancellationToken))
            {
                await channel.BasicAckAsync(result.DeliveryTag, false, cancellationToken);
                replayed++;
            }
            else
            {
                failed++;
            }
        }

        await channel.CloseAsync(cancellationToken);

        return new KafkaDlqReplayResponse(replayed, 0, failed);
    }

    // RabbitMQ tek mesajı silebilir: kayıt DLQ'dan kalıcı olarak kaldırılır.
    public async Task DismissAsync(int partition, long offset)
    {
        EnsureEnabled();
        if (!await WithMessageAsync(offset, (_, _) => Task.FromResult(true), CancellationToken.None))
            throw new ForecastException(Lang.T("Kayıt bulunamadı.", "Message not found."), StatusCodes.Status404NotFound);

        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("RabbitMQ DLQ message {DlqId} deleted from the admin panel.", offset);
    }

    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        EnsureEnabled();
        await using var channel = await rabbit.CreateChannelAsync(false, cancellationToken);
        var deleted = (int)await channel.QueuePurgeAsync(Opt.DlqQueue, cancellationToken);
        await channel.CloseAsync(cancellationToken);
        logger.LogWarning("RabbitMQ DLQ purged from the admin panel: {Count} messages deleted.", deleted);

        return deleted;
    }

    // Bilerek bozuk test mesajı (maç bilgisi yok) ana kuyruğa; tüketici JsonException ile DLQ'ya taşır.
    public async Task<DlqTestResponse> SendTestAsync(CancellationToken cancellationToken)
    {
        EnsureEnabled();
        await rabbit.PublishAsync(Opt.Queue, KafkaDlqService.TestMessageBody,
            RabbitMqConnection.Headers(0, KafkaClientFactory.ForecastGeneratedEventType, null), cancellationToken);
        logger.LogWarning("DLQ test message sent to {Queue} from the admin panel.", Opt.Queue);

        return new DlqTestResponse(Broker, Opt.Queue);
    }

    /*
     * Kimliği verilen DLQ kaydını bulur ve işlemi uygular; işlem true dönerse kayıt DLQ'dan silinir (ack). Diğer okunan kayıtlar kanal kapanınca kuyruğa geri döner.
     * Dönüş: kayıt bulundu mu.
     */
    private async Task<bool> WithMessageAsync(long dlqId, Func<string, IDictionary<string, object?>?, Task<bool>> action, CancellationToken cancellationToken)
    {
        await using var channel = await rabbit.CreateChannelAsync(false, cancellationToken);
        var total = (int)await channel.MessageCountAsync(Opt.DlqQueue, cancellationToken);
        var found = false;
        for (var i = 0; i < total && !found; i++)
        {
            if (await channel.BasicGetAsync(Opt.DlqQueue, false, cancellationToken) is not { } result)
                break;

            if (RabbitMqConnection.ReadLong(result.BasicProperties.Headers, RabbitMqConnection.DlqIdHeader) != dlqId)
                continue;

            found = true;
            if (await action(Encoding.UTF8.GetString(result.Body.Span), result.BasicProperties.Headers))
                await channel.BasicAckAsync(result.DeliveryTag, false, cancellationToken);
        }

        await channel.CloseAsync(cancellationToken);

        return found;
    }

    private async Task<bool> TryReplayAsync(string body, IDictionary<string, object?>? original, CancellationToken cancellationToken)
    {
        var headers = (original ?? new Dictionary<string, object?>())
            .Where(h => h.Key is not KafkaClientFactory.ErrorHeader and not RabbitMqConnection.DlqIdHeader)
            .ToDictionary(h => h.Key, h => h.Value);
        var dlqId = RabbitMqConnection.ReadLong(original, RabbitMqConnection.DlqIdHeader);
        headers[KafkaDlqService.ReplayedFromHeader] = $"{Opt.DlqQueue}#{dlqId}";
        try
        {
            await rabbit.PublishAsync(Opt.Queue, body, headers, cancellationToken);
            if (logger.IsEnabled(LogLevel.Information))
                logger.LogInformation("RabbitMQ DLQ message {DlqId} replayed to {Queue}.", dlqId, Opt.Queue);

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "RabbitMQ DLQ message {DlqId} could not be replayed.", dlqId);

            return false;
        }
    }

    private void EnsureEnabled()
    {
        if (!Opt.Enabled)
            throw new ForecastException(Lang.T("RabbitMQ kapalı.", "RabbitMQ is disabled."), StatusCodes.Status409Conflict);
    }

    /// <summary>
    /// DLQ mesajını panel satırına çevirir: kimlik dlq-id başlığından, maç bilgisi gövdeden (bozuksa gövdenin başı), hata nedeni error başlığından.
    /// </summary>
    /// <param name="body">Mesaj gövdesi</param>
    /// <param name="headers">Mesaj başlıkları</param>
    /// <param name="timestamp">Mesajın yazılma zamanı (saniye)</param>
    /// <returns>Panel satırı</returns>
    public static KafkaDlqMessageResponse ToResponse(string body, IDictionary<string, object?>? headers, AmqpTimestamp timestamp)
    {
        var (match, kickoff, preview) = KafkaDlqService.Describe(body);

        return new KafkaDlqMessageResponse(
            0,
            RabbitMqConnection.ReadLong(headers, RabbitMqConnection.DlqIdHeader) ?? 0,
            timestamp.UnixTime > 0 ? DateTimeOffset.FromUnixTimeSeconds(timestamp.UnixTime).ToLocalTime() : DateTimeOffset.MinValue,
            (int)(RabbitMqConnection.ReadLong(headers, RabbitMqConnection.FixtureIdHeader) ?? 0),
            match,
            kickoff,
            RabbitMqConnection.ReadHeader(headers, KafkaClientFactory.ErrorHeader),
            preview,
            null);
    }
}