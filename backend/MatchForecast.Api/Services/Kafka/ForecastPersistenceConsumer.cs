using MatchForecast.Common.Enums;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.Persistence;

namespace MatchForecast.Api.Services.Kafka;

/*
 * "forecast.generated" topic'ini okuyup tahminleri veritabanına (forecasts tablosu) yazar.
 *
 * Teslim garantisi: at-least-once. Offset yalnızca kayıt başarılı olunca commit edilir; uygulama kayıttan sonra, commit'ten önce kapanırsa mesaj tekrar gelir. Bu güvenlidir çünkü ForecastStore.SaveAsync idempotent'tir (fixture_id başına tek satır; varsa günceller; işlem satırı başlıktaki request-id ile tekil).
 *
 * Hata yönetimi:
 * - Bozuk mesaj (JSON okunamıyor): tekrar denemek işe yaramaz, doğrudan DLQ'ya.
 * - DB hatası: MaxPersistAttempts kez artan beklemeyle denenir, olmazsa DLQ'ya. DLQ'ya da yazılamazsa (Kafka gitti) offset geri sarılır (Seek) ve mesaj sonra yeniden işlenir; hiçbir tahmin sessizce kaybolmaz.
 *
 * Consume() bloklayan bir çağrıdır; döngü ayrı bir thread'de çalışır ki host'un açılışı beklemesin.
 */
public sealed class ForecastPersistenceConsumer(
    IServiceScopeFactory scopeFactory,
    IProducer<int, string> producer,
    IOptions<KafkaOptions> options,
    ILogger<ForecastPersistenceConsumer> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);
    private readonly KafkaOptions _opt = options.Value;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(async () =>
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Hata dışarı kaçarsa BackgroundService host'u durdurur. Kalıcı kayıt kritik değil (publisher DB fallback'i var), yalnızca loglanır.
            logger.LogError(ex, "Kafka forecast consumer stopped unexpectedly.");
        }
    }, stoppingToken);

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        await EnsureTopicsAsync(cancellationToken);

        using var consumer = KafkaClientFactory.CreateConsumer(_opt, logger);
        consumer.Subscribe(_opt.ForecastGeneratedTopic);
        logger.LogInformation("Kafka consumer started. Topic: {Topic}, Group: {Group}", _opt.ForecastGeneratedTopic, _opt.PersistenceGroupId);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ConsumeResult<int, string>? result = null;
                try
                {
                    result = consumer.Consume(cancellationToken);
                    if (result?.Message is null)
                        continue;

                    await HandleAsync(result, cancellationToken);
                    consumer.Commit(result);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (ConsumeException ex)
                {
                    // Broker geçici olarak yok, topic henüz yok vb. librdkafka kendisi yeniden bağlanır.
                    logger.LogWarning(ex, "Kafka consume error: {Reason}", ex.Error.Reason);
                    await DelayAsync(RetryDelay, cancellationToken);
                }
                catch (Exception ex)
                {
                    // Mesaj işlenemedi ve DLQ'ya da taşınamadı: commit edilmez, offset geri sarılır, biraz sonra tekrar denenir.
                    logger.LogError(ex, "Kafka message could not be processed; it will be retried. Offset: {Offset}", result?.TopicPartitionOffset);
                    TrySeek(consumer, result);
                    await DelayAsync(RetryDelay, cancellationToken);
                }
            }
        }
        finally
        {
            // Grup üyeliğinden düzgün çıkar; partition'lar beklemeden diğer instance'lara dağıtılır.
            consumer.Close();
        }
    }

    /*
     * event-type başlığına göre: ForecastViewed => görüntüleme satırı (gövde ForecastView); diğerleri (ForecastGenerated ve başlıksız eski mesajlar) => tahmin + üretim satırı. Görüntülemede request-id yoksa mesaj anlamsızdır, DLQ'ya gider.
     */
    private async Task HandleAsync(ConsumeResult<int, string> result, CancellationToken cancellationToken)
    {
        var request = ReadRequest(result.Message.Headers);
        var isView = ReadHeader(result.Message.Headers, KafkaClientFactory.EventTypeHeader) == KafkaClientFactory.ForecastViewedEventType;
        Func<Task> persist;
        int fixtureId;
        try
        {
            if (isView)
            {
                var view = DeserializeView(result.Message.Value);
                var info = request ?? throw new JsonException("Forecast view message has no request-id header.");
                fixtureId = view.FixtureId;
                persist = () => PersistViewAsync(view, info, cancellationToken);
            }
            else
            {
                var forecast = Deserialize(result.Message.Value);
                fixtureId = forecast.Match.Id;
                persist = () => PersistAsync(forecast, request, cancellationToken);
            }
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Invalid forecast message at {Offset}; moving to DLQ.", result.TopicPartitionOffset);
            await SendToDlqAsync(result, ex, cancellationToken);

            return;
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await persist();

                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (attempt >= _opt.MaxPersistAttempts)
                {
                    logger.LogError(ex, "Forecast message for fixture {FixtureId} could not be saved after {Attempts} attempts; moving to DLQ.", fixtureId, attempt);
                    await SendToDlqAsync(result, ex, cancellationToken);

                    return;
                }

                logger.LogWarning(ex, "Saving forecast message for fixture {FixtureId} failed (attempt {Attempt}/{Max}).", fixtureId, attempt, _opt.MaxPersistAttempts);
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
            }
        }
    }

    public static ForecastView DeserializeView(string json)
    {
        var view = JsonSerializer.Deserialize<ForecastView>(json, KafkaClientFactory.JsonOptions)
                   ?? throw new JsonException("Empty forecast view message.");

        return view.FixtureId > 0 ? view : throw new JsonException("Forecast view message has no fixture id.");
    }

    private static string? ReadHeader(Headers? headers, string name) =>
        headers is not null && headers.TryGetLastBytes(name, out var b) ? Encoding.UTF8.GetString(b) : null;

    /*
     * JSON geçerli olsa da maç bilgisi yoksa (ör. "{}") mesaj bozuk sayılır ve JsonException ile DLQ'ya gider.
     * Bu kontrol olmazsa kayıt sırasında NullReferenceException oluşur; catch bloğundaki log da Match.Id'ye eriştiği için ikinci hata yeniden deneme/DLQ akışını atlar ve aynı mesaj sonsuza kadar tekrar işlenip partition'ı kilitlerdi.
     */
    public static ForecastResult Deserialize(string json)
    {
        var forecast = JsonSerializer.Deserialize<ForecastResult>(json, KafkaClientFactory.JsonOptions)
                       ?? throw new JsonException("Empty forecast message.");

        return forecast.Match is null
            ? throw new JsonException("Forecast message has no match.")
            : forecast;
    }

    /*
     * İşlem bilgisi başlıklardan okunur. request-id yoksa (bu özellikten önce üretilmiş mesaj) ya da geçersizse null: tahmin yine kaydedilir, yalnızca işlem satırı yazılmaz. Başlatan yoksa "system", zaman yoksa şimdi.
     */
    public static ForecastRequestInfo? ReadRequest(Headers? headers) =>
        ReadRequestFrom(name => headers is not null && headers.TryGetLastBytes(name, out var b) ? Encoding.UTF8.GetString(b) : null);

    // Başlık okuyucusundan (Kafka ya da RabbitMQ başlıkları; adlar aynı) işlem bilgisi.
    public static ForecastRequestInfo? ReadRequestFrom(Func<string, string?> read)
    {
        if (!Guid.TryParse(read(KafkaClientFactory.RequestIdHeader), out var id))
            return null;

        var at = DateTimeOffset.TryParse(read(KafkaClientFactory.RequestedAtHeader), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTimeOffset.Now;
        var kind = Enum.TryParse<ForecastRequestKind>(read(KafkaClientFactory.RequestKindHeader), out var k) ? k : ForecastRequestKind.Generated;

        return new ForecastRequestInfo(id, read(KafkaClientFactory.InitiatedByHeader) is { Length: > 0 } by ? by : MatchForecast.Data.Entity.ForecastInitiators.System, at, kind);
    }

    // ForecastStore ve AppDbContext scoped; singleton consumer her mesaj için kendi scope'unu açar.
    public Task PersistAsync(ForecastResult forecast, CancellationToken cancellationToken) => PersistAsync(forecast, null, cancellationToken);

    public async Task PersistAsync(ForecastResult forecast, ForecastRequestInfo? request, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ForecastStore>();
        await store.SaveAsync(forecast, request, cancellationToken);
    }

    public async Task PersistViewAsync(ForecastView view, ForecastRequestInfo request, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ForecastStore>();
        await store.SaveViewAsync(view, request, cancellationToken);
    }

    private async Task SendToDlqAsync(ConsumeResult<int, string> result, Exception error, CancellationToken cancellationToken)
    {
        // Orijinal başlıklar korunur, hata nedeni eklenir; DLQ'daki mesaj sorun giderildikten sonra elle yeniden işlenebilir.
        var headers = result.Message.Headers ?? new Headers();
        headers.Add(KafkaClientFactory.ErrorHeader, Encoding.UTF8.GetBytes($"{error.GetType().Name}: {error.Message}"));

        await producer.ProduceAsync(_opt.ForecastGeneratedDlqTopic, new Message<int, string>
        {
            Key = result.Message.Key,
            Value = result.Message.Value,
            Headers = headers
        }, cancellationToken);
    }

    /*
     * Topic'leri yoksa oluşturur (varsa dokunmaz). Kafka henüz ayağa kalkmadıysa (docker compose'da API önce açılabilir) erişilene kadar bekler; bu sırada API çalışmaya devam eder, publisher da DB fallback'ine düşer.
     */
    private async Task EnsureTopicsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var admin = KafkaClientFactory.CreateAdminClient(_opt);
                await admin.CreateTopicsAsync(
                    [
                        new TopicSpecification { Name = _opt.ForecastGeneratedTopic, NumPartitions = _opt.TopicPartitions, ReplicationFactor = _opt.TopicReplicationFactor },
                        new TopicSpecification { Name = _opt.ForecastGeneratedDlqTopic, NumPartitions = 1, ReplicationFactor = _opt.TopicReplicationFactor }
                    ],
                    new CreateTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(10) });

                return;
            }
            catch (CreateTopicsException ex) when (ex.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
            {
                return; // Topic'ler zaten var.
            }
            catch (Exception ex) when (ex is KafkaException)
            {
                logger.LogWarning(ex, "Kafka is not reachable at {Servers}; retrying topic setup in {Delay}s.", _opt.BootstrapServers, RetryDelay.TotalSeconds);
                await DelayAsync(RetryDelay, cancellationToken);
            }
        }
    }

    // Rebalance sırasında partition bu instance'tan alınmışsa Seek hata verir; o durumda mesajı yeni sahibi zaten işler.
    private void TrySeek(IConsumer<int, string> consumer, ConsumeResult<int, string>? result)
    {
        if (result is null)
            return;

        try
        {
            consumer.Seek(result.TopicPartitionOffset);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not rewind to offset {Offset}.", result.TopicPartitionOffset);
        }
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try { await Task.Delay(delay, cancellationToken); }
        catch (OperationCanceledException) { }
    }
}