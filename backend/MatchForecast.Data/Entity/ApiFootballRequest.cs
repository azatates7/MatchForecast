namespace MatchForecast.Data.Entity;

/*
 * Futbol verisi sağlayıcısına (API-Football ya da Bzzoiro; Source) giden her HTTP isteğinin kaydı (fikstür ve sonuç istemcileri; önbellekten dönen cevaplar kotayı harcamadığı için yazılmaz). ApiFootballQuotaHandler ve BzzoiroRequestHandler doldurur, ApiFootballRequestLogWriter toplu yazar ve ApiFootballRequestLog.RetentionDays günden eskileri siler. Yönetim panelinde AI kullanımı sekmesinde özetlenir.
 * Success: HTTP 2xx ve cevabın "errors" alanı boş (API-Football hataları 200 ile döner: kota, plan, hatalı parametre).
 */
public sealed class ApiFootballRequest
{
    public const string ApiFootball = "ApiFootball";
    public const string Bzzoiro = "Bzzoiro";

    public long Id { get; set; }

    // İsteğin gittiği sağlayıcı. v2 (Java) bu kolonu yazmaz; varsayılanı API-Football'dur.
    public string Source { get; set; } = ApiFootball;

    // Yol, sorgusuz ("fixtures", "fixtures/events", "odds", "standings" ...)
    public string Endpoint { get; set; } = string.Empty;

    // Sorgu ("date=2026-12-07&timezone=..."); uzunsa kısaltılır.
    public string? Query { get; set; }

    public int StatusCode { get; set; }
    public bool Success { get; set; }

    // API-Football'un "errors" alanı ya da HTTP hatası (kısaltılmış); başarılıysa null.
    public string? Error { get; set; }

    public int DurationMs { get; set; }

    // Cevaptaki günlük kalan istek (x-ratelimit-requests-remaining); başlık yoksa null.
    public int? Remaining { get; set; }

    public DateTime CreatedAt { get; set; }
}