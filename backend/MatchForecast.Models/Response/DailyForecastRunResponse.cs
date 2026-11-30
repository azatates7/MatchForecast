namespace MatchForecast.Models.Response;

/// <summary>Gece maç analizi işinin bir çalışmasının özeti.</summary>
/// <param name="Force">true: elle başlatıldı, tahminler yeniden üretildi (önbellektekilerin üzerine yazıldı)</param>
/// <param name="Generated">Üretilen tahmin sayısı (AI çağrıldı)</param>
/// <param name="AlreadyCached">Önbellekte zaten hazır olduğu için atlanan maç sayısı (yalnızca gece çalışmasında)</param>
/// <param name="Failed">Üretilemeyen maçlar ("Ev – Deplasman")</param>
public sealed record DailyForecastRunResponse(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    bool Force,
    int Total,
    int Generated,
    int AlreadyCached,
    IReadOnlyList<string> Failed);

/// <summary>Çalışmakta olan işin durumu (her maçtan sonra güncellenir).</summary>
/// <param name="Current">Şu an analiz edilen maç ("Ev – Deplasman"); null = maçlar henüz listelenmedi</param>
public sealed record DailyForecastProgressResponse(DateTimeOffset StartedAt, bool Force, int Total, int Done, string? Current);

/// <summary>GET /api/admin/jobs/daily-forecasts: zamanlama, varsa süren çalışma ve son çalışma.</summary>
/// <param name="Enabled">false: DailyForecast:Enabled=false, Hangfire kapalı</param>
/// <param name="Cron">Geçerli zamanlama (Hangfire'daki; panelden değiştirildiyse yenisi)</param>
/// <param name="Time">Cron her gün tek saatse o saat ("00:15"); başka biçimdeyse null</param>
/// <param name="NextRun">Sonraki zamanlanmış çalışma; bilinmiyorsa null</param>
public sealed record DailyForecastJobStatusResponse(
    bool Enabled,
    string Cron,
    string? Time,
    string TimeZone,
    DateTimeOffset? NextRun,
    DailyForecastProgressResponse? Running,
    DailyForecastRunResponse? LastRun);