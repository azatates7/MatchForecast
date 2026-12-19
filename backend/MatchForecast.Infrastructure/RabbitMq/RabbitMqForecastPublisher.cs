using System.Text.Json;
using MatchForecast.Infrastructure.Kafka;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Persistence;
using MatchForecast.Models.Response;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.RabbitMq;

/*
 * RabbitMQ açıkken IForecastStore bu sınıftır (KafkaForecastPublisher'ın RabbitMQ karşılığı). ForecastService değişmez: store.SaveAsync çağırır, tahmin ana kuyruğa yazılır; veritabanına RabbitMqPersistenceConsumer yazar.
 * - Gövde ve başlıklar Kafka mesajıyla aynıdır (event-type, schema-version, request-id…; maç numarası fixture-id başlığında).
 * - Fallback: RabbitMQ'ya ulaşılamazsa ya da PublishTimeoutMs içinde onay gelmezse tahmin doğrudan veritabanına yazılır (DatabaseStoreKey). O da başarısız olursa exception ForecastService'e çıkar (orada loglanıp yutulur).
 */
public sealed class RabbitMqForecastPublisher(
    RabbitMqConnection rabbit,
    [FromKeyedServices(KafkaForecastPublisher.DatabaseStoreKey)] IForecastStore databaseStore,
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqForecastPublisher> logger) : IForecastStore
{
    public async Task SaveAsync(ForecastResult result, ForecastRequestInfo? request, CancellationToken cancellationToken)
    {
        try
        {
            await rabbit.PublishAsync(options.Value.Queue, JsonSerializer.Serialize(result, KafkaClientFactory.JsonOptions),
                RabbitMqConnection.Headers(result.Match.Id, KafkaClientFactory.ForecastGeneratedEventType, request), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Forecast for fixture {FixtureId} could not be published to RabbitMQ; writing directly to the database.", result.Match.Id);
            await databaseStore.SaveAsync(result, request, cancellationToken);
        }
    }

    public async Task SaveViewAsync(ForecastView view, ForecastRequestInfo request, CancellationToken cancellationToken)
    {
        try
        {
            await rabbit.PublishAsync(options.Value.Queue, JsonSerializer.Serialize(view, KafkaClientFactory.JsonOptions),
                RabbitMqConnection.Headers(view.FixtureId, KafkaClientFactory.ForecastViewedEventType, request), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Forecast view for fixture {FixtureId} could not be published to RabbitMQ; writing directly to the database.", view.FixtureId);
            await databaseStore.SaveViewAsync(view, request, cancellationToken);
        }
    }

    // Okuma kuyruktan geçmez; doğrudan veritabanından.
    public Task<ForecastResult?> GetSavedAsync(int fixtureId, CancellationToken cancellationToken) => databaseStore.GetSavedAsync(fixtureId, cancellationToken);
}