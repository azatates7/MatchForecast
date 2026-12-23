using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Matches;
using MatchForecast.Api.Services.Security;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Common;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Controllers;

/*
 * Maç bilgilerini elle düzeltme (matches.manage yetkisi; Admin örtük olarak sahip). Admin panelindeki "Maç bilgileri" sekmesi kullanır. Şimdilik yalnızca yayıncı kanalı; yeni alanlar MatchInfoRequest + match_overrides kolonu olarak eklenir.
 * - GET: düzeltme girilmiş maçlar (en yeni maç önce, en fazla 100).
 * - GET {fixtureId}: maçın bilgisi, varsa düzeltmesi ve kendiliğinden bulunan yayıncı (yayıncının sayfası, yoksa araştırma) (karşılaştırma için). Maç yoksa 404.
 * - PUT {fixtureId} { "broadcast": "Tabii Spor 1" }: düzeltmeyi kaydeder; tüm alanlar boşsa satırı siler. Ad tek biçimde saklanır ("tabii spor 1" => "Tabii Spor 1"). Hemen geçerlidir: tahmin ekranı ve ana sayfa kartları bir sonraki istekte yeni değeri gösterir (MatchOverrideStore önbelleği silinir; tahmin önbelleğine dokunulmaz, AI çağrılmaz).
 * - DELETE {fixtureId}: düzeltmeyi kaldırır; araştırmanın bulduğu değer geri gelir.
 */
[ApiController]
[Route("api/admin/match-info")]
[RequirePermission(PermissionKeys.MatchesManage)]
public sealed class MatchInfoController(
    AppDbContext db,
    IOddsProvider odds,
    MatchOverrideStore overrides,
    BroadcastPages broadcastPages,
    ForecastService forecasts,
    ILogger<MatchInfoController> logger,
    TimeProvider clock) : ControllerBase
{
    private const int ListLimit = 100;

    [HttpGet]
    public async Task<IReadOnlyList<MatchInfoResponse>> GetAll(CancellationToken cancellationToken) =>
        (await db.MatchOverrides.AsNoTracking()
            .OrderByDescending(x => x.Kickoff).ThenByDescending(x => x.UpdatedAt)
            .Take(ListLimit).ToListAsync(cancellationToken))
        .Select(x => ToResponse(x, null)).ToList();

    [HttpGet("{fixtureId:int}")]
    public async Task<ActionResult<MatchInfoResponse>> Get(int fixtureId, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(fixtureId, cancellationToken);
        if (match is null)
            return MatchNotFound(fixtureId);

        var saved = await db.MatchOverrides.AsNoTracking().FirstOrDefaultAsync(x => x.FixtureId == fixtureId, cancellationToken);
        var detected = (await broadcastPages.GetAsync(cancellationToken)).GetValueOrDefault(fixtureId)
            ?? (await forecasts.GetStoredForecastAsync(fixtureId, cancellationToken))?.Absences?.Broadcast;

        return saved is null
            ? new MatchInfoResponse(fixtureId, Label(match), match.League, match.Kickoff, null, Normalize(detected), null, null)
            : ToResponse(saved, Normalize(detected));
    }

    [HttpPut("{fixtureId:int}")]
    public async Task<ActionResult<MatchInfoResponse>> Save(int fixtureId, MatchInfoRequest request, CancellationToken cancellationToken)
    {
        var match = await odds.GetMatchAsync(fixtureId, cancellationToken);
        if (match is null)
            return MatchNotFound(fixtureId);

        var broadcast = Normalize(request.Broadcast);
        var saved = await db.MatchOverrides.FirstOrDefaultAsync(x => x.FixtureId == fixtureId, cancellationToken);
        if (broadcast is null)
        {
            // Tüm düzeltme alanları boş: satır tutulmaz.
            if (saved is not null)
            {
                db.MatchOverrides.Remove(saved);
                await db.SaveChangesAsync(cancellationToken);
                await overrides.InvalidateAsync();
                logger.LogInformation("Match info override {FixtureId} cleared by {User}", fixtureId, User.Identity?.Name);
            }

            return await Get(fixtureId, cancellationToken);
        }

        if (saved is null)
        {
            saved = new MatchOverride { FixtureId = fixtureId };
            db.MatchOverrides.Add(saved);
        }

        saved.MatchLabel = Label(match);
        saved.League = match.League;
        saved.Kickoff = TimeZoneInfo.ConvertTime(match.Kickoff, IstanbulTime.Zone).DateTime;
        saved.Broadcast = broadcast;
        saved.UpdatedAt = clock.GetLocalNow().DateTime;
        saved.UpdatedBy = User.Identity?.Name;
        await db.SaveChangesAsync(cancellationToken);
        await overrides.InvalidateAsync();
        logger.LogInformation("Match info override {FixtureId} set (broadcast {Broadcast}) by {User}", fixtureId, broadcast, saved.UpdatedBy);

        return await Get(fixtureId, cancellationToken);
    }

    [HttpDelete("{fixtureId:int}")]
    public async Task<IActionResult> Remove(int fixtureId, CancellationToken cancellationToken)
    {
        // ExecuteDeleteAsync yerine bul + sil: tablo küçük, testlerdeki InMemory sağlayıcı toplu silmeyi desteklemez.
        var saved = await db.MatchOverrides.FirstOrDefaultAsync(x => x.FixtureId == fixtureId, cancellationToken);
        if (saved is null)
            return NotFound();

        db.MatchOverrides.Remove(saved);
        await db.SaveChangesAsync(cancellationToken);
        await overrides.InvalidateAsync();
        logger.LogInformation("Match info override {FixtureId} removed by {User}", fixtureId, User.Identity?.Name);

        return NoContent();
    }

    private static string Label(MatchSummary match) => $"{match.HomeTeam} – {match.AwayTeam}";

    private static string? Normalize(string? broadcast) =>
        string.IsNullOrWhiteSpace(broadcast) ? null : GeminiAbsenceResearcher.BroadcasterName(broadcast.Trim());

    private static MatchInfoResponse ToResponse(MatchOverride x, string? detected) =>
        new(x.FixtureId, x.MatchLabel, x.League, x.Kickoff is { } kickoff ? Istanbul(kickoff) : null, x.Broadcast, detected,
            Istanbul(x.UpdatedAt), x.UpdatedBy);

    // Entity zamanları İstanbul yerel saatiyle (Kind = Unspecified) tutulur.
    private static DateTimeOffset Istanbul(DateTime local) =>
        new(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), IstanbulTime.Zone.GetUtcOffset(local));

    private ObjectResult MatchNotFound(int fixtureId) => Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T(
        $"{fixtureId} numaralı maç bulunamadı.", $"Match {fixtureId} was not found."));
}