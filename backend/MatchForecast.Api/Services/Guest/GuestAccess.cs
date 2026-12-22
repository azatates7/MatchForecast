using System.Security.Claims;
using MatchForecast.Api.Options;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Guest;

/*
 * Misafir (Guest rolü) kısıtları. Frontend'deki gizleme yalnızca görünüm içindir; asıl kontrol burada, API tarafında yapılır.
 * - Yalnızca bugünün maçları (tarih parametresi yok sayılır).
 * - Yalnızca tek lig (GuestLeague): bağlandığı ülkenin popüler birinci ligi (Türkiye => Süper Lig, Almanya => Bundesliga ...), popüler ligi olmayan ülkede İngiltere / Premier League. Ülke, Cloudflare'in eklediği CF-IPCountry header'ından okunur (LeagueFor).
 * - Cache temizleyemez, toplu AI tahmini (popular/forecasts) çalıştıramaz.
 */
public static class GuestAccess
{
    // Cloudflare'in istemci IP'sinden bulduğu ülke kodu (ISO 3166-1 alpha-2; "XX" = bilinmiyor).
    public const string CountryHeader = "CF-IPCountry";

    // Misafire kapalı uçlar için: [Authorize(Policy = GuestAccess.NotGuestPolicy)]. Rolü olmayan kullanıcılar etkilenmez.
    public const string NotGuestPolicy = "NotGuest";

    public static bool IsGuest(ClaimsPrincipal user) => user.IsInRole(RoleNames.Guest);

    // "Bugün" sunucunun saat diliminden bağımsız olarak İstanbul saatine göre hesaplanır (fikstürler de bu saat diliminde gelir).
    // Uygulama kodu DI'daki TimeProvider'ı kullanır (clock.GetIstanbulToday()); bu sistem saatli kısayol testler içindir.
    public static DateOnly Today => IstanbulTime.Today;

    /// <summary>
    /// İsteğin geldiği ülkenin kodu.
    /// Header yalnızca API'ye sadece Cloudflare üzerinden erişilebiliyorsa (RateLimiting:TrustCloudflareHeader) dikkate alınır; aksi halde istemci header'ı kendisi gönderebilir.
    /// </summary>
    /// <param name="http">İstek bağlamı.</param>
    /// <returns>Büyük harfle ülke kodu ("DE"); header yoksa, güvenilmiyorsa veya ülke bilinmiyorsa ("XX") null.</returns>
    public static string? CountryCode(HttpContext http)
    {
        if (http.RequestServices.GetService<IOptions<RateLimitOptions>>()?.Value.TrustCloudflareHeader != true)
            return null;

        var code = http.Request.Headers[CountryHeader].ToString().Trim().ToUpperInvariant();

        return code.Length == 2 && code != "XX" ? code : null;
    }

    /// <summary>
    /// Misafirin göreceği lig: ülkenin popüler birinci ligi (Almanya =&gt; Bundesliga), popüler ligi olmayan ülkede Premier League, ülke bilinmiyorsa Süper Lig.
    /// </summary>
    /// <param name="http">İstek bağlamı.</param>
    /// <returns>Misafirin ligi.</returns>
    public static GuestLeague LeagueFor(HttpContext http) =>
        CountryCode(http) is { } code ? GuestLeague.ByCountry.GetValueOrDefault(code, GuestLeague.Default) : GuestLeague.Home;

    /// <summary>
    /// Kullanıcı dil seçmediyse arayüzün açılacağı dil: Türkiye'den Türkçe, Almanya'dan Almanca, diğer ülkelerden İngilizce.
    /// </summary>
    /// <param name="http">İstek bağlamı.</param>
    /// <returns>"tr", "de" veya "en"; ülke bilinmiyorsa null (tarayıcı dili geçerli kalır).</returns>
    public static string? DefaultLang(HttpContext http) => CountryCode(http) switch
    {
        null => null,
        "TR" => "tr",
        "DE" => "de",
        _ => "en",
    };

    // league verilmezse Türkiye / Süper Lig (gece işi de bu ligi "yerli" sayar, DailyForecastJob.IsDomestic).
    public static bool IsAllowed(MatchSummary match, GuestLeague? league = null) => (league ?? GuestLeague.Home).Contains(match);

    // Maçın günü de İstanbul saatine çevrilerek bulunur; Kickoff hangi offset ile gelirse gelsin sonuç aynı olur.
    public static bool IsAllowedToday(MatchSummary match, GuestLeague? league = null) =>
        IsAllowed(match, league) && IstanbulTime.LocalDate(match.Kickoff) == Today;

    public static IReadOnlyList<MatchSummary> Filter(IReadOnlyList<MatchSummary> matches, GuestLeague? league = null) =>
        matches.Where(m => IsAllowed(m, league)).ToList();
}
