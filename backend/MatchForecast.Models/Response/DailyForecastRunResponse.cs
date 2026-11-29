namespace MatchForecast.Models.Response;

/// <summary>Gece maç analizi işinin son çalışması (GET /api/admin/jobs/daily-forecasts).</summary>
/// <param name="Generated">Yeni üretilen tahmin sayısı (AI çağrıldı)</param>
/// <param name="AlreadyCached">Önbellekte zaten hazır olan, atlanan maç sayısı</param>
/// <param name="Failed">Üretilemeyen maçlar ("Ev – Deplasman")</param>
public sealed record DailyForecastRunResponse(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    int Total,
    int Generated,
    int AlreadyCached,
    IReadOnlyList<string> Failed);