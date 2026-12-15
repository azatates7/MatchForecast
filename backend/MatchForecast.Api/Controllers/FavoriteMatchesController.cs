using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Security;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Controllers;

/*
 * Giriş yapmış kullanıcının favori maçları (maç listesindeki yıldız). Favori maç için kadrolar açıklanınca ve maç başlayınca push bildirimi gider (FavoriteNotificationWorker). Misafir hesabı paylaşılan bir hesap olduğu için kapalıdır.
 * - GET: dünden bu yana başlayan / başlayacak favorilerin fikstür id'leri.
 * - GET pending: bildirimi beklenen favoriler (zil paneli): takımlar, saat, kadro / başlama bildiriminin durumu.
 * - PUT / DELETE: idempotent; güncel listeyi döner. Bitmiş / ertelenmiş maç eklenemez. Kullanıcı başına en fazla MaxFavorites.
 */
[ApiController]
[Route("api/me/favorite-matches")]
[Authorize(Policy = GuestAccess.NotGuestPolicy)]
public sealed class FavoriteMatchesController(AppDbContext db, IOddsProvider odds, IOptions<PushOptions> push, TimeProvider clock) : ControllerBase
{
    public const int MaxFavorites = 50;

    // Bildirim durumu: gönderildi, bekliyor ya da kullanıcı o türü kapattı.
    public const string Sent = "sent", Pending = "pending", Off = "off";

    public sealed record PendingFavorite(int FixtureId, string HomeTeam, string AwayTeam, DateTimeOffset Kickoff, string LineupsStatus, string KickoffStatus);

    /*
     * Zil panelindeki liste ve rozet: en az bir bildirimi hâlâ bekleyen favoriler (başlama saatine göre). Veri yalnızca match_favorites ve kullanıcı tercihinden okunur (API-Football'a gidilmez). Başlama saatinden KickoffGraceMinutes fazla geçmiş maç listede yoktur (bildirim taraması onu artık göndermez).
     */
    [HttpGet("pending")]
    public async Task<ActionResult<List<PendingFavorite>>> GetPending(CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        var prefs = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.LineupNotificationsOff, u.KickoffNotificationsOff })
            .FirstOrDefaultAsync(cancellationToken);
        var lineupsOff = prefs?.LineupNotificationsOff ?? false;
        var kickoffOff = prefs?.KickoffNotificationsOff ?? false;

        var from = clock.GetIstanbulNow().DateTime.AddMinutes(-Math.Max(1, push.Value.KickoffGraceMinutes));
        var rows = await db.MatchFavorites.AsNoTracking()
            .Where(x => x.UserId == userId && x.Kickoff >= from && (x.LineupsNotifiedAt == null || x.KickoffNotifiedAt == null))
            .OrderBy(x => x.Kickoff)
            .ToListAsync(cancellationToken);

        static string Status(DateTime? notifiedAt, bool off) => notifiedAt is not null ? Sent : off ? Off : Pending;

        return rows
            .Select(x => new PendingFavorite(x.FixtureId, x.HomeTeam, x.AwayTeam,
                new DateTimeOffset(DateTime.SpecifyKind(x.Kickoff, DateTimeKind.Unspecified), IstanbulTime.Zone.GetUtcOffset(x.Kickoff)),
                Status(x.LineupsNotifiedAt, lineupsOff), Status(x.KickoffNotifiedAt, kickoffOff)))
            .Where(x => x.LineupsStatus == Pending || x.KickoffStatus == Pending)
            .ToList();
    }

    [HttpGet]
    public async Task<ActionResult<List<int>>> Get(CancellationToken cancellationToken) =>
        User.GetUserId() is { } userId ? await ListAsync(userId, cancellationToken) : Unauthorized();

    [HttpPut("{fixtureId:int}")]
    public async Task<ActionResult<List<int>>> Add(int fixtureId, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        if (await db.MatchFavorites.AnyAsync(x => x.UserId == userId && x.FixtureId == fixtureId, cancellationToken))
            return await ListAsync(userId, cancellationToken);

        var match = await odds.GetMatchAsync(fixtureId, cancellationToken);
        if (match is null)
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));

        if (MatchStatus.IsFinished(match.Status))
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: Lang.T("Bitmiş ya da ertelenmiş maç favorilere eklenemez.", "A finished or postponed match cannot be added to favourites."));

        if (await db.MatchFavorites.CountAsync(x => x.UserId == userId && x.Kickoff >= Since(), cancellationToken) >= MaxFavorites)
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: Lang.T($"En fazla {MaxFavorites} favori maç eklenebilir.", $"You can add at most {MaxFavorites} favourite matches."));

        db.MatchFavorites.Add(new MatchFavorite
        {
            UserId = userId,
            FixtureId = fixtureId,
            Kickoff = TimeZoneInfo.ConvertTime(match.Kickoff, IstanbulTime.Zone).DateTime,
            HomeTeam = Trim(match.HomeTeam),
            AwayTeam = Trim(match.AwayTeam)
        });
        await db.SaveChangesAsync(cancellationToken);

        return await ListAsync(userId, cancellationToken);
    }

    [HttpDelete("{fixtureId:int}")]
    public async Task<ActionResult<List<int>>> Remove(int fixtureId, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        var existing = await db.MatchFavorites.FirstOrDefaultAsync(x => x.UserId == userId && x.FixtureId == fixtureId, cancellationToken);
        if (existing is not null)
        {
            db.MatchFavorites.Remove(existing);
            await db.SaveChangesAsync(cancellationToken);
        }

        return await ListAsync(userId, cancellationToken);
    }

    // Dünün başı (İstanbul): gece yarısını geçen maç da listede kalsın.
    private DateTime Since() => clock.GetIstanbulNow().Date.AddDays(-1);

    private static string Trim(string name) => name.Length > 200 ? name[..200] : name;

    private Task<List<int>> ListAsync(int userId, CancellationToken cancellationToken)
    {
        var since = Since();

        return db.MatchFavorites.AsNoTracking()
            .Where(x => x.UserId == userId && x.Kickoff >= since)
            .OrderBy(x => x.Kickoff)
            .Select(x => x.FixtureId)
            .ToListAsync(cancellationToken);
    }
}