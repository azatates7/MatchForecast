namespace MatchForecast.Models.Response;

/// <summary>Gece maç analizi işinin bir çalışmasının özeti.</summary>
/// <param name="Force">true: elle başlatıldı, tahminler yeniden üretildi (önbellektekilerin üzerine yazıldı)</param>
/// <param name="TriggeredBy">Elle başlatanın kullanıcı adı; zamanlanmış çalışmada null</param>
/// <param name="Generated">Üretilen tahmin sayısı (AI çağrıldı)</param>
/// <param name="AlreadyCached">Önbellekte zaten hazır olduğu için atlanan maç sayısı (yalnızca zamanlanmış çalışmada)</param>
/// <param name="Failed">Üretilemeyen maçlar ("Ev – Deplasman")</param>
public sealed record DailyForecastRunResponse(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    bool Force,
    string? TriggeredBy,
    int Total,
    int Generated,
    int AlreadyCached,
    IReadOnlyList<string> Failed,
    IReadOnlyList<int>? FixtureIds = null);

/// <summary>Çalışmakta olan işin durumu (her maçtan sonra güncellenir).</summary>
/// <param name="TriggeredBy">Elle başlatanın kullanıcı adı; zamanlanmış çalışmada null</param>
/// <param name="Current">Şu an analiz edilen maç ("Ev – Deplasman"); null = maçlar henüz listelenmedi</param>
public sealed record DailyForecastProgressResponse(
    DateTimeOffset StartedAt, bool Force, string? TriggeredBy, int Total, int Done, string? Current);

/// <summary>GET /api/admin/jobs/daily-forecasts: zamanlama, varsa süren çalışma ve son çalışma.</summary>
/// <param name="Enabled">false: DailyForecast:Enabled=false, Hangfire kapalı</param>
/// <param name="Times">Her gün çalışma saatleri ("00:15", "12:15"), sıralı</param>
/// <param name="Cron">Yalnızca saat listesine çevrilemeyen eski bir cron kullanılıyorsa dolu (ör. "0 3 * * 1")</param>
/// <param name="NextRun">Bütün saatler içinde en yakın çalışma; bilinmiyorsa null</param>
/// <param name="ScheduleUpdatedBy">Saatleri panelden en son değiştiren; hiç değiştirilmediyse null</param>
/// <param name="RecentRuns">Son çalışmalar, en yeni önce (en fazla 3)</param>
/// <param name="PreMatchEnabled">Maç öncesi tekil yenileme açık mı (Forecast:PreMatchRefresh ve Hangfire)</param>
/// <param name="PreMatchMinutes">Maçtan kaç dakika önce yenilendiği (Forecast:PreMatchMinutes)</param>
/// <param name="RecentPreMatchRuns">Maç öncesi yenilemenin son çalışmaları, en yeni önce (en fazla 5)</param>
public sealed record DailyForecastJobStatusResponse(
    bool Enabled,
    IReadOnlyList<string> Times,
    string? Cron,
    string TimeZone,
    DateTimeOffset? NextRun,
    string? ScheduleUpdatedBy,
    DateTimeOffset? ScheduleUpdatedAt,
    DailyForecastProgressResponse? Running,
    IReadOnlyList<DailyForecastRunResponse> RecentRuns,
    bool PreMatchEnabled = false,
    int PreMatchMinutes = 0,
    IReadOnlyList<DailyForecastRunResponse>? RecentPreMatchRuns = null);