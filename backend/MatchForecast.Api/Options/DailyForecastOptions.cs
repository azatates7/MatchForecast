namespace MatchForecast.Api.Options;

/*
 * Gece maç analizi (DailyForecast bölümü; Hangfire ile çalışan DailyForecastJob).
 * - Enabled: false ise Hangfire hiç başlatılmaz (testler, yerel geliştirme).
 * - Cron: çalışma zamanı, TimeZone'a göre. Varsayılan "15 0 * * *" = her gün 00:15. Birden fazla saat için ör. "15 0,9,13,17 * * *".
 * - PopularCount: Süper Lig maçlarına ek olarak analiz edilecek, Süper Lig dışındaki popüler maç sayısı.
 */
public sealed class DailyForecastOptions
{
    public const string Section = "DailyForecast";

    public bool Enabled { get; set; } = true;
    public string Cron { get; set; } = "15 0 * * *";
    public string TimeZone { get; set; } = "Europe/Istanbul";
    public int PopularCount { get; set; } = 10;
}