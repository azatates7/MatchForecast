namespace MatchForecast.Api.Options;

/*
 * Gece maç analizi (DailyForecast bölümü; Hangfire ile çalışan DailyForecastJob).
 * - Enabled: false ise Hangfire hiç başlatılmaz (testler, yerel geliştirme).
 * - Times: her gün çalışma saatleri (TimeZone'a göre), virgülle ayrılmış "SS:dd" listesi, ör. "00:15,12:15". Her saat Hangfire'da ayrı bir recurring job olur. Admin panelinden (Zamanlanmış işler) yönetilir ve app_settings'e yazılır.
 * - Cron: eski / gelişmiş ayar; yalnızca Times boşsa kullanılır. "dakika saat * * *" biçimindeyse saat olarak okunur, başka biçimdeyse (ör. "0 3 * * 1") tek bir job olarak aynen kaydedilir.
 * - PopularCount: Süper Lig ve Türkiye Kupası maçlarına ek olarak analiz edilecek, bunlar dışındaki popüler maç sayısı.
 * - MaxMatches: gece işinin bir günde seçeceği en çok maç (üst sınır). Süper Lig / Türkiye Kupası / popüler takım maçları önce, popüler ligler lig sırasıyla sonra alınır; fazlası kesilir. 0 = sınırsız.
 * Her zaman alınacak takımlar ayar değil, popular_teams tablosudur (admin paneli => Zamanlanmış işler => Popüler takımlar).
 */
public sealed class DailyForecastOptions
{
    public const string Section = "DailyForecast";

    public bool Enabled { get; set; } = true;
    public string Times { get; set; } = "";
    public string Cron { get; set; } = "45 23 * * *";
    public string TimeZone { get; set; } = "Europe/Istanbul";
    public int PopularCount { get; set; } = 30;
    public int MaxMatches { get; set; } = 40;
}