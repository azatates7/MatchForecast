using System.Text;
using System.Text.Json;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Kafka;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.RabbitMq;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace MatchForecast.Api.Services.RabbitMq;

/*
 * Ana kuyruğu okuyup tahminleri veritabanına yazar (ForecastPersistenceConsumer'ın RabbitMQ karşılığı; mesaj biçimi ve kayıt mantığı aynı).
 *
 * Teslim garantisi: at-least-once. Mesaj yalnızca kayıt başarılı olunca (ya da DLQ'ya taşınınca) onaylanır (ack); uygulama arada kapanırsa mesaj tekrar gelir. ForecastStore.SaveAsync idempotent olduğu için güvenlidir.
 *
 * Hata yönetimi:
 * - Bozuk mesaj (JSON okunamıyor, maç bilgisi yok): tekrar denemek işe yaramaz, doğrudan DLQ'ya.
 * - DB hatası: MaxPersistAttempts kez artan beklemeyle denenir, olmazsa DLQ'ya.
 * - DLQ'ya taşınan mesaja orijinal başlıklar, hata nedeni (error) ve panelde kullanılan kimlik (dlq-id) eklenir.
 * - DLQ'ya da yazılamazsa mesaj onaylanmaz, kuyruğa geri bırakılır (nack, requeue) ve biraz sonra yeniden işlenir; hiçbir tahmin sessizce kaybolmaz.
 *
 * Bağlantı koparsa ya da RabbitMQ henüz ayakta değilse (docker compose'da API önce açılabilir) erişilene kadar RetryDelay aralıkla yeniden bağlanılır; bu sırada yayıncı DB fallback'ine düşer.
 */
public sealed class RabbitMqPersistenceConsumer(
    RabbitMqConnection rabbit,
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqPersistenceConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);
    private readonly RabbitMqOptions _opt = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var channel = await rabbit.CreateChannelAsync(false, stoppingToken);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                channel.ChannelShutdownAsync += (_, _) =>
                {
                    closed.TrySetResult();

                    return Task.CompletedTask;
                };
                await channel.BasicQosAsync(0, (ushort)Math.Clamp(_opt.Prefetch, 1, 100), false, stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += (_, delivery) => OnReceivedAsync(channel, delivery, stoppingToken);
                await channel.BasicConsumeAsync(_opt.Queue, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);
                logger.LogInformation("RabbitMQ consumer started. Queue: {Queue}", _opt.Queue);

                // Kanal kapanana (bağlantı koptu) ya da uygulama kapanana kadar bekler; kanal kapanırsa döngü yeniden bağlanır.
                await closed.Task.WaitAsync(stoppingToken);
                logger.LogWarning("RabbitMQ consumer channel closed; reconnecting in {Delay}s.", RetryDelay.TotalSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Hata dışarı kaçarsa BackgroundService host'u durdurur; kalıcı kayıt kritik değil (yayıncının DB fallback'i var), loglanıp yeniden denenir.
                logger.LogWarning(ex, "RabbitMQ consumer could not connect to {Host}:{Port}; retrying in {Delay}s.", _opt.HostName, _opt.Port, RetryDelay.TotalSeconds);
            }

            await DelayAsync(RetryDelay, stoppingToken);
        }
    }

    private async Task OnReceivedAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken cancellationToken)
    {
        var headers = delivery.BasicProperties.Headers;
        var body = Encoding.UTF8.GetString(delivery.Body.Span);
        try
        {
            var error = await ProcessAsync(body, name => RabbitMqConnection.ReadHeader(headers, name), cancellationToken);
            if (error is not null)
                await SendToDlqAsync(body, headers, error, cancellationToken);

            await channel.BasicAckAsync(delivery.DeliveryTag, false, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Kapanış: onaylanmayan mesaj kanal kapanınca kuyruğa geri döner.
        }
        catch (Exception ex)
        {
            // Mesaj kaydedilemedi ve DLQ'ya da taşınamadı: kuyruğa geri bırakılır, biraz bekleyip tekrar denenir.
            logger.LogError(ex, "RabbitMQ message could not be processed; it will be retried.");
            await DelayAsync(RetryDelay, cancellationToken);
            await channel.BasicNackAsync(delivery.DeliveryTag, false, true, CancellationToken.None);
        }
    }

    /// <summary>
    /// Mesajı işler: event-type başlığına göre görüntüleme ya da tahmin kaydı, DB hatasında MaxPersistAttempts kez dener.
    /// Dönüş null ise kayıt başarılı; değilse mesaj DLQ'ya taşınmalı ve dönen metin hata nedenidir.
    /// </summary>
    /// <param name="body">Mesaj gövdesi (JSON)</param>
    /// <param name="header">Başlık okuyucusu (ad =&gt; değer)</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Hata nedeni ya da null</returns>
    public async Task<string?> ProcessAsync(string body, Func<string, string?> header, CancellationToken cancellationToken)
    {
        var request = ForecastPersistenceConsumer.ReadRequestFrom(header);
        var isView = header(KafkaClientFactory.EventTypeHeader) == KafkaClientFactory.ForecastViewedEventType;
        Func<Task> persist;
        int fixtureId;
        try
        {
            if (isView)
            {
                var view = ForecastPersistenceConsumer.DeserializeView(body);
                var info = request ?? throw new JsonException("Forecast view message has no request-id header.");
                fixtureId = view.FixtureId;
                persist = () => PersistAsync(store => store.SaveViewAsync(view, info, cancellationToken));
            }
            else
            {
                var forecast = ForecastPersistenceConsumer.Deserialize(body);
                fixtureId = forecast.Match.Id;
                persist = () => PersistAsync(store => store.SaveAsync(forecast, request, cancellationToken));
            }
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Invalid forecast message in RabbitMQ queue {Queue}; moving to DLQ.", _opt.Queue);

            return Error(ex);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await persist();

                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (attempt >= _opt.MaxPersistAttempts)
                {
                    logger.LogError(ex, "Forecast message for fixture {FixtureId} could not be saved after {Attempts} attempts; moving to DLQ.", fixtureId, attempt);

                    return Error(ex);
                }

                logger.LogWarning(ex, "Saving forecast message for fixture {FixtureId} failed (attempt {Attempt}/{Max}).", fixtureId, attempt, _opt.MaxPersistAttempts);
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
            }
        }
    }

    // Kafka DLQ'su ile aynı biçim: "TürAdı: mesaj".
    private static string Error(Exception ex) => $"{ex.GetType().Name}: {ex.Message}";

    // ForecastStore ve AppDbContext scoped; singleton tüketici her mesaj için kendi scope'unu açar.
    private async Task PersistAsync(Func<ForecastStore, Task> save)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await save(scope.ServiceProvider.GetRequiredService<ForecastStore>());
    }

    // Orijinal başlıklar korunur, hata nedeni ve panel kimliği eklenir; DLQ'daki mesaj sorun giderildikten sonra panelden yeniden işlenebilir.
    private Task SendToDlqAsync(string body, IDictionary<string, object?>? original, string error, CancellationToken cancellationToken)
    {
        var headers = DlqHeaders(original, error);
        logger.LogWarning("Message moved to RabbitMQ DLQ {Queue}: {Error}", _opt.DlqQueue, error);

        return rabbit.PublishAsync(_opt.DlqQueue, body, headers, cancellationToken);
    }

    /// <summary>
    /// DLQ mesajının başlıkları: orijinal başlıklar (eski hata ve kimlik hariç), yeni hata nedeni ve yeni DLQ kimliği.
    /// </summary>
    /// <param name="original">Orijinal başlıklar (null olabilir)</param>
    /// <param name="error">Hata nedeni</param>
    /// <returns>Başlık sözlüğü</returns>
    public static Dictionary<string, object?> DlqHeaders(IDictionary<string, object?>? original, string error)
    {
        var headers = (original ?? new Dictionary<string, object?>())
            .Where(h => h.Key is not KafkaClientFactory.ErrorHeader and not RabbitMqConnection.DlqIdHeader)
            .ToDictionary(h => h.Key, h => h.Value);
        headers[KafkaClientFactory.ErrorHeader] = error;
        headers[RabbitMqConnection.DlqIdHeader] = RabbitMqConnection.NextDlqId();

        return headers;
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Kapanış: beklemeden çıkılır.
        }
    }
}