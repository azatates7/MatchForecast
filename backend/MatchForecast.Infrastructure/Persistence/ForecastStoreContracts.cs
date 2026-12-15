using MatchForecast.Common.Enums;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Response;

namespace MatchForecast.Infrastructure.Persistence;

// Tahmin kaydının sözleşmesi. Uygulamaları: ForecastStore (Api, doğrudan veritabanı) ve KafkaForecastPublisher (Infrastructure, Kafka açıkken; ulaşılamazsa veritabanı uygulamasına düşer). ForecastService yalnızca bu arayüzü bilir.

/*
 * Tahmin üretiminin işlem bilgisi (forecast_requests satırı). Üretim anında ForecastService oluşturur; Kafka'da mesaj başlıklarıyla taşınır (tahmin gövdesine girmez: önbelleğe ve kullanıcıya dönen cevaba başlatan bilgisi karışmasın).
 */
public sealed record ForecastRequestInfo(Guid UniqueId, string InitiatedBy, DateTimeOffset RequestedAt,
    ForecastRequestKind Kind = ForecastRequestKind.Generated)
{
    public static ForecastRequestInfo New(string? initiatedBy, ForecastRequestKind kind = ForecastRequestKind.Generated) =>
        new(Guid.CreateVersion7(), string.IsNullOrWhiteSpace(initiatedBy) ? ForecastInitiators.System : initiatedBy.Trim(), DateTimeOffset.Now, kind);
}

public interface IForecastStore
{
    // request null ise (eski mesaj, test) yalnızca tahmin kaydı güncellenir, işlem satırı yazılmaz.
    Task SaveAsync(ForecastResult result, ForecastRequestInfo? request, CancellationToken cancellationToken);

    // Hazır tahminin görüntülenmesi: yalnızca işlem satırı (Kind = View); tahmin kaydına dokunulmaz.
    Task SaveViewAsync(ForecastView view, ForecastRequestInfo request, CancellationToken cancellationToken);

    // Maç için kaydedilmiş son tahmin (forecasts.result_json); yoksa null. Önbellekten düşmüş bitmiş maçlar için.
    Task<ForecastResult?> GetSavedAsync(int fixtureId, CancellationToken cancellationToken);
}

/// <summary>
/// Görüntüleme mesajının gövdesi: tahminin tamamı değil, işlem satırı için gereken maç bilgisi.
/// </summary>
public sealed record ForecastView(int FixtureId, DateTimeOffset Kickoff);