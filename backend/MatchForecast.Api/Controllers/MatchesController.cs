using MatchForecast.Models.Common;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.ApiFootball;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Security.Guest;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MatchForecast.Api.Controllers;

[ApiController]
[Route("api/matches")]
public sealed class MatchesController(IOddsProvider odds, ForecastService forecastService, IRedisCacheService cache, ForecastDailyLimit dailyLimit) : ControllerBase
{
    // Toplu uçlar en fazla bu kadar maç işler: popüler tahminlerde her maç ayrı bir AI çağrısı olabilir.
    private const int MaxPopularCount = 10;

    /// <summary>Verilen tarihteki maçları döner. Tarih yoksa veya geçersizse bugün kullanılır. Misafir: yalnızca bugünün Süper Lig maçları; matches.any-date yetkisi olmayanlar: bugün ve yarın.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MatchSummary>>> GetMatches([FromQuery] string? date, CancellationToken ct)
    {
        if (GuestAccess.IsGuest(User))
            return Ok(GuestAccess.Filter(await odds.GetMatchesAsync(GuestAccess.Today, ct)));

        var day = ParseDate(date);
        if (!MatchDateAccess.IsAllowed(User, day))
            return DateNotAllowed();

        var result = await odds.GetMatchesAsync(day, ct);
        return Ok(result);
    }

    /*
     * Tahmini önbellekte hazır olan (anında açılan) maçların ID'leri; liste bunları işaretler. Maç listesi önbellekten okunur, her maç için yalnızca Redis'te anahtar varlığına bakılır: AI veya ek API-Football isteği yapılmaz.
     */
    [HttpGet("analyzed")]
    public async Task<ActionResult<IReadOnlyList<int>>> GetAnalyzed([FromQuery] string? date, CancellationToken ct)
    {
        IReadOnlyList<MatchSummary> matches;
        if (GuestAccess.IsGuest(User))
            matches = GuestAccess.Filter(await odds.GetMatchesAsync(GuestAccess.Today, ct));
        else
        {
            var day = ParseDate(date);
            if (!MatchDateAccess.IsAllowed(User, day))
                return DateNotAllowed();
            matches = await odds.GetMatchesAsync(day, ct);
        }

        var checks = await Task.WhenAll(matches.Select(async m => (m.Id, Exists: await cache.ExistsAsync(ForecastService.CacheKey(m.Id)))));
        return Ok(checks.Where(x => x.Exists).Select(x => x.Id).ToList());
    }

    /// <summary>Günün popüler maçlarını döner (varsayılan 10).</summary>
    [HttpGet("popular")]
    public async Task<ActionResult<IReadOnlyList<MatchSummary>>> GetPopular([FromQuery] string? date, [FromQuery] int? count, CancellationToken ct)
    {
        if (GuestAccess.IsGuest(User))
            return Ok(GuestAccess.Filter(await odds.GetPopularMatchesAsync(GuestAccess.Today, ClampCount(count), ct)));

        var day = ParseDate(date);
        if (!MatchDateAccess.IsAllowed(User, day))
            return DateNotAllowed();

        var result = await odds.GetPopularMatchesAsync(day, ClampCount(count), ct);
        return Ok(result);
    }

    /// <summary>Günün popüler maçları için toplu tahmin üretir.</summary>
    [HttpGet("popular/forecasts")]
    [EnableRateLimiting(RateLimitOptions.AiPolicy)]
    // Toplu AI çağrısı (10 maça kadar); günlük maç sınırını atlamasın diye yalnızca sınırsız kullanıcılara (Admin dahil) açık. Misafire kapalı.
    [RequirePermission(PermissionKeys.ForecastUnlimited)]
    public async Task<ActionResult<IReadOnlyList<ForecastResult>>> GetPopularForecasts(
        [FromQuery] string? date, [FromQuery] int? count, [FromQuery] bool? refresh, CancellationToken ct)
    {
        var day = ParseDate(date);
        if (!MatchDateAccess.IsAllowed(User, day))
            return DateNotAllowed();

        var result = await forecastService.GetPopularForecastsAsync(day, ClampCount(count), CanRefresh(refresh), ct, Initiator);
        return Ok(result.Select(ForViewer).ToList());
    }

    /// <summary>Maç için AI tahmini üretir (gol/korner/kart beklentileri ve 10 tahmin); refresh=true ise önbelleği atlar.</summary>
    // Canlı veya bitmiş maçın olayları: gol (skor, asist), kart, oyuncu değişikliği, penaltı, VAR. Başlamamış maçta boş.
    // Ekran canlı maçta dakikada bir sorar; sağlayıcı 60 sn önbellekler (maç başına dakikada en fazla 1 API isteği).
    // Misafir yalnızca analiz edebildiği maçları görür (bugünün izinli maçları).
    /*
     * Tek maçın güncel durumu (skor, dakika, İY, stat). Listede olmayan seçili maç için: bitince listeden düşen maç ya da başka günden bağlantıyla açılan maç. Ekran canlıyken dakikada bir sorar; önbellek canlıda 1 dk olduğundan maç başına dakikada en fazla bir API-Football isteği olur.
     */
    [HttpGet("{id:int}")]
    public async Task<ActionResult<MatchSummary>> GetMatch(int id, CancellationToken ct)
    {
        var match = await odds.GetMatchAsync(id, ct);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));
        return Ok(match);
    }

    [HttpGet("{id:int}/events")]
    public async Task<ActionResult<IReadOnlyList<MatchEvent>>> GetEvents(int id, CancellationToken ct)
    {
        var match = await odds.GetMatchAsync(id, ct);
        if (match is null || (GuestAccess.IsGuest(User) && !GuestAccess.IsAllowedToday(match)))
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));
        return Ok(await odds.GetEventsAsync(match, ct));
    }

    [HttpGet("{id:int}/forecast")]
    [EnableRateLimiting(RateLimitOptions.AiPolicy)]
    public async Task<ActionResult<ForecastResult>> GetForecast(int id, [FromQuery] bool? refresh, CancellationToken ct)
    {
        // Misafir yalnızca bugünün Süper Lig maçlarını analiz edebilir; diğerleri yokmuş gibi 404 döner (AI çağrılmaz).
        if (GuestAccess.IsGuest(User))
        {
            var match = await odds.GetMatchAsync(id, ct);
            if (match is null || !GuestAccess.IsAllowedToday(match))
                return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));
        }

        // Günlük maç sınırı (ForecastDailyLimit): bugün açılmış maçlar sınırdan bağımsız tekrar açılır.
        if (!await dailyLimit.CanOpenAsync(User, id))
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, detail: Lang.T(
                $"Günlük analiz hakkın doldu ({dailyLimit.Limit}/{dailyLimit.Limit}). Bugün açtığın maçları tekrar görüntüleyebilirsin; yeni maçlar gece yarısı (TSİ) açılır.",
                $"You have used all your daily analyses ({dailyLimit.Limit}/{dailyLimit.Limit}). You can still view the matches you opened today; new matches unlock at midnight (Istanbul time)."));

        var result = await forecastService.GetForecastAsync(id, CanRefresh(refresh), ct, Initiator);
        await dailyLimit.RecordAsync(User, id);
        // Resmi 11 (sonradan açıklandıysa) ve maç öncesi yenileme zamanı; Hangfire kapalıysa yenileme planlanmaz.
        result = await forecastService.WithLiveDetailsAsync(result,
            HttpContext.RequestServices.GetService<Hangfire.IRecurringJobManager>() is not null, ct);
        return Ok(ForViewer(result));
    }

    // Piyasa karşılaştırması deneme aşamasında: yalnızca forecast.market yetkisi olanlara (Admin dahil) döner. Önbellekteki kayıt herkes için ortaktır, alan burada çıkarılır.
    private ForecastResult ForViewer(ForecastResult result) =>
        result.Market is null || PermissionPolicy.HasPermission(User, PermissionKeys.ForecastMarket) ? result : result with { Market = null };

    private ObjectResult DateNotAllowed() => Problem(statusCode: StatusCodes.Status400BadRequest,
        detail: Lang.T("Yalnızca bugünün ve yarının maçları görüntülenebilir.", "Only today's and tomorrow's matches can be viewed."));

    private static int ClampCount(int? count) => Math.Clamp(count ?? MaxPopularCount, 1, MaxPopularCount);

    /*
     * Önbelleği atlayıp AI'ı yeniden çağırmak forecast.refresh yetkisi (Admin dahil) ister; diğerleri için refresh yok sayılır.
     * Frontend'in "tekrar dene" butonu (refresh=true) yalnızca hata sonrası görünür; o durumda cache'te kayıt olmadığından normal kullanıcı için de AI yeniden çağrılır, yani davranış bozulmaz.
     */
    // İşlem kaydındaki başlatan: giriş yapmış kullanıcının adı, yoksa "guest".
    private string Initiator => User.Identity?.Name is { Length: > 0 } name ? name : "guest";

    private bool CanRefresh(bool? refresh) => refresh == true && PermissionPolicy.HasPermission(User, PermissionKeys.ForecastRefresh);

    private static DateOnly ParseDate(string? date) =>
        DateOnly.TryParse(date, out var d) ? d : GuestAccess.Today; // Tarih yoksa İstanbul'a göre bugün.
}