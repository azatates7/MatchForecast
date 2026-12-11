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
 * - Yalnızca tek lig (API-Football'daki ülke ve lig adı): Türkiye'den erişimde Türkiye / Süper Lig, Türkiye dışından
 *   erişimde İngiltere / Premier League. Ülke, Cloudflare'in eklediği CF-IPCountry header'ından okunur (IsAbroad).
 * - Cache temizleyemez, toplu AI tahmini (popular/forecasts) çalıştıramaz.
 */
public static class GuestAccess
{
    public const string Country = "Turkey";
    public const string League = "Süper Lig";
    public const string AbroadCountry = "England";
    public const string AbroadLeague = "Premier League";

    // Cloudflare'in istemci IP'sinden bulduğu ülke kodu (ISO 3166-1 alpha-2; "XX" = bilinmiyor).
    public const string CountryHeader = "CF-IPCountry";

    // Misafire kapalı uçlar için: [Authorize(Policy = GuestAccess.NotGuestPolicy)]. Rolü olmayan kullanıcılar etkilenmez.
    public const string NotGuestPolicy = "NotGuest";

    public static bool IsGuest(ClaimsPrincipal user) => user.IsInRole(RoleNames.Guest);

    // "Bugün" sunucunun saat diliminden bağımsız olarak İstanbul saatine göre hesaplanır (fikstürler de bu saat diliminde gelir).
    // Uygulama kodu DI'daki TimeProvider'ı kullanır (clock.GetIstanbulToday()); bu sistem saatli kısayol testler içindir.
    public static DateOnly Today => IstanbulTime.Today;

    /// <summary>
    /// İstek Türkiye dışından mı geliyor.
    /// Header yalnızca API'ye sadece Cloudflare üzerinden erişilebiliyorsa (RateLimiting:TrustCloudflareHeader) dikkate alınır; aksi halde istemci header'ı kendisi gönderebilir.
    /// Header yoksa, güvenilmiyorsa veya ülke bilinmiyorsa ("XX") Türkiye kabul edilir (önceki davranış).
    /// </summary>
    /// <param name="http">İstek bağlamı.</param>
    /// <returns>Ülke biliniyor ve Türkiye değilse true.</returns>
    public static bool IsAbroad(HttpContext http)
    {
        if (http.RequestServices.GetService<IOptions<RateLimitOptions>>()?.Value.TrustCloudflareHeader != true)
            return false;

        var code = http.Request.Headers[CountryHeader].ToString().Trim();

        return code.Length == 2
            && !string.Equals(code, "TR", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(code, "XX", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Misafirin görebileceği ligin frontend anahtarı ("Ülke / Lig").
    /// </summary>
    /// <param name="abroad">İstek Türkiye dışından mı (IsAbroad).</param>
    /// <returns>"Turkey / Süper Lig" veya "England / Premier League".</returns>
    public static string LeagueKey(bool abroad) => abroad ? $"{AbroadCountry} / {AbroadLeague}" : $"{Country} / {League}";

    // abroad=false: Türkiye / Süper Lig (gece işi de bu ligi "yerli" sayar, DailyForecastJob.IsDomestic).
    public static bool IsAllowed(MatchSummary match, bool abroad = false) =>
        string.Equals(match.Country, abroad ? AbroadCountry : Country, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(match.League, abroad ? AbroadLeague : League, StringComparison.OrdinalIgnoreCase);

    // Maçın günü de İstanbul saatine çevrilerek bulunur; Kickoff hangi offset ile gelirse gelsin sonuç aynı olur.
    public static bool IsAllowedToday(MatchSummary match, bool abroad = false) =>
        IsAllowed(match, abroad) && IstanbulTime.LocalDate(match.Kickoff) == Today;

    public static IReadOnlyList<MatchSummary> Filter(IReadOnlyList<MatchSummary> matches, bool abroad = false) =>
        matches.Where(m => IsAllowed(m, abroad)).ToList();
}