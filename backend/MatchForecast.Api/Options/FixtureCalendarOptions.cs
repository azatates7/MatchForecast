namespace MatchForecast.Api.Options;

/*
 * Popüler liglerin önümüzdeki fikstürü (FixtureCalendar bölümü; FixtureCalendarWorker).
 * - Enabled: false ise dosya hiç güncellenmez; var olan dosya okunmaya devam eder.
 * - Path: dosyanın yeri; göreliyse uygulama klasörüne göre. Canlıda kalıcı volume olmalı (docker-compose.prod.yml: ./storage).
 * - DaysAhead: kaç gün ilerisine kadar alınır; gün başına bir istek. Haftada bir yenilendiği için 37 gün, hafta sonunda bile en az 30 gün demektir.
 * - RefreshDays: dosya bu kadar günden eskiyse yenilenir.
 * - MinRemainingQuota: API-Football günlük kotasında bu kadar istek kalınca güncelleme durur; canlı skor ve analizler istek bulabilsin.
 * - DelayMs: istekler arası bekleme (dakikalık sınır için).
 */
public sealed class FixtureCalendarOptions
{
    public const string Section = "FixtureCalendar";

    public bool Enabled { get; set; } = true;
    public string Path { get; set; } = "storage/fixtures.json";
    public int DaysAhead { get; set; } = 37;
    public int RefreshDays { get; set; } = 7;
    public int MinRemainingQuota { get; set; } = 100;
    public int DelayMs { get; set; } = 1000;
}
