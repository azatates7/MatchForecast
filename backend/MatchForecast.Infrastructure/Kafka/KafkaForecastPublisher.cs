using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Persistence;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.Kafka;

/*
 * Kafka açıkken IForecastStore bu sınıftır. ForecastService değişmez: hâlâ store.SaveAsync çağırır, ama tahmin artık doğrudan veritabanına değil "forecast.generated" topic'ine yazılır. DB'ye yazımı ForecastPersistenceConsumer yapar.
 *
 * - Key = fixtureId: aynı maçın olayları aynı partition'a düşer ve sırayla işlenir (refresh ile üretilen yeni tahmin, eskisinin üzerine yazılır, araya girmez).
 * - ProduceAsync broker onayı (acks=all) gelene kadar bekler; dönüş = mesaj Kafka'da kalıcı.
 * - İşlem bilgisi (forecast_requests: benzersiz kimlik, başlatan, zaman) mesaj başlıklarında taşınır; tüketici tahminle aynı yazımda işlem satırını ekler. Kimlik üretimde verildiği için tekrar gelen mesaj ikinci satır oluşturmaz.
 * - Görüntüleme (önbellekten verilen tahmin) aynı topic'e event-type = ForecastViewed ile, yalnızca maç numarası ve başlama zamanı taşıyan küçük gövdeyle yazılır. Aynı anahtar (maç) olduğu için o maçın mesajlarıyla aynı partition'dadır; tüketici, DLQ ve yeniden gönderme ortak kullanılır.
 * - Fallback: Kafka'ya ulaşılamazsa (MessageTimeoutMs içinde onay yok) tahmin eskisi gibi doğrudan DB'ye yazılır (DatabaseStoreKey ile kayıtlı IForecastStore = Api'deki ForecastStore).
 *   O da başarısız olursa exception ForecastService'e çıkar; orada zaten loglanıp yutuluyor (fail-open).
 */
public sealed class KafkaForecastPublisher(
    IProducer<int, string> producer,
    [FromKeyedServices(KafkaForecastPublisher.DatabaseStoreKey)] IForecastStore databaseStore,
    IOptions<KafkaOptions> options,
    ILogger<KafkaForecastPublisher> logger) : IForecastStore
{
    // Fallback olarak kullanılan veritabanı uygulaması (Api'deki ForecastStore) bu anahtarla kayıtlıdır.
    public const string DatabaseStoreKey = "database";

    private readonly KafkaOptions _opt = options.Value;

    public async Task SaveAsync(ForecastResult result, ForecastRequestInfo? request, CancellationToken cancellationToken)
    {
        var message = Message(result.Match.Id, JsonSerializer.Serialize(result, KafkaClientFactory.JsonOptions),
            KafkaClientFactory.ForecastGeneratedEventType, request);

        try
        {
            var delivery = await producer.ProduceAsync(_opt.ForecastGeneratedTopic, message, cancellationToken);
            logger.LogDebug("Forecast for fixture {FixtureId} published to {TopicPartitionOffset}.", result.Match.Id, delivery.TopicPartitionOffset);
        }
        catch (Exception ex) when (ex is ProduceException<int, string> or KafkaException)
        {
            logger.LogWarning(ex, "Forecast for fixture {FixtureId} could not be published to Kafka; writing directly to the database.", result.Match.Id);
            await databaseStore.SaveAsync(result, request, cancellationToken);
        }
    }

    public async Task SaveViewAsync(ForecastView view, ForecastRequestInfo request, CancellationToken cancellationToken)
    {
        var message = Message(view.FixtureId, JsonSerializer.Serialize(view, KafkaClientFactory.JsonOptions),
            KafkaClientFactory.ForecastViewedEventType, request);
        try
        {
            await producer.ProduceAsync(_opt.ForecastGeneratedTopic, message, cancellationToken);
        }
        catch (Exception ex) when (ex is ProduceException<int, string> or KafkaException)
        {
            logger.LogWarning(ex, "Forecast view for fixture {FixtureId} could not be published to Kafka; writing directly to the database.", view.FixtureId);
            await databaseStore.SaveViewAsync(view, request, cancellationToken);
        }
    }

    // Okuma Kafka'dan geçmez; doğrudan veritabanından.
    public Task<ForecastResult?> GetSavedAsync(int fixtureId, CancellationToken cancellationToken) => databaseStore.GetSavedAsync(fixtureId, cancellationToken);

    // Anahtar = maç numarası; işlem bilgisi (request-id, initiated-by, requested-at) başlıklarda.
    private static Message<int, string> Message(int fixtureId, string value, string eventType, ForecastRequestInfo? request)
    {
        var message = new Message<int, string>
        {
            Key = fixtureId,
            Value = value,
            Headers = new Headers
            {
                { KafkaClientFactory.EventTypeHeader, Encoding.UTF8.GetBytes(eventType) },
                { KafkaClientFactory.SchemaVersionHeader, Encoding.UTF8.GetBytes(KafkaClientFactory.ForecastGeneratedSchemaVersion) }
            }
        };
        if (request is not null)
        {
            message.Headers.Add(KafkaClientFactory.RequestIdHeader, Encoding.UTF8.GetBytes(request.UniqueId.ToString()));
            message.Headers.Add(KafkaClientFactory.InitiatedByHeader, Encoding.UTF8.GetBytes(request.InitiatedBy));
            message.Headers.Add(KafkaClientFactory.RequestedAtHeader, Encoding.UTF8.GetBytes(request.RequestedAt.ToString("O")));
            message.Headers.Add(KafkaClientFactory.RequestKindHeader, Encoding.UTF8.GetBytes(request.Kind.ToString()));
        }

        return message;
    }
}