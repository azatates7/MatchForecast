using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Security;
using MatchForecast.Common;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Controllers;

/*
 * Giriş yapmış kullanıcının favori maçları (maç listesindeki yıldız). Favori maç için kadrolar açıklanınca ve maç başlayınca
 * push bildirimi gider (FavoriteNotificationWorker). Misafir hesabı paylaşılan bir hesap olduğu için kapalıdır.
 * - GET: dünden bu yana başlayan / başlayacak favorilerin fikstür id'leri.
 * - PUT / DELETE: idempotent; güncel listeyi döner. Bitmiş / ertelenmiş maç eklenemez. Kullanıcı başına en fazla MaxFavorites.
 */
[ApiController]
[Route("api/me/favorite-matches")]
[Authorize(Policy = GuestAccess.NotGuestPolicy)]
public sealed class FavoriteMatchesController(AppDbContext db, IOddsProvider odds) : ControllerBase
{
    public const int MaxFavorites = 50;

    [HttpGet]
    public async Task<ActionResult<List<int>>> Get(CancellationToken ct) =>
        User.GetUserId() is { } userId ? await ListAsync(userId, ct) : Unauthorized();

    [HttpPut("{fixtureId:int}")]
    public async Task<ActionResult<List<int>>> Add(int fixtureId, CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();
        if (await db.MatchFavorites.AnyAsync(x => x.UserId == userId && x.FixtureId == fixtureId, ct))
            return await ListAsync(userId, ct);

        var match = await odds.GetMatchAsync(fixtureId, ct);
        if (match is null)
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Maç bulunamadı.", "Match not found."));
        if (MatchStatus.IsFinished(match.Status))
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                detail: Lang.T("Bitmiş ya da ertelenmiş maç favorilere eklenemez.", "A finished or postponed match cannot be added to favourites."));
        if (await db.MatchFavorites.CountAsync(x => x.UserId == userId && x.Kickoff >= Since(), ct) >= MaxFavorites)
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
        await db.SaveChangesAsync(ct);
        return await ListAsync(userId, ct);
    }

    [HttpDelete("{fixtureId:int}")]
    public async Task<ActionResult<List<int>>> Remove(int fixtureId, CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();
        var existing = await db.MatchFavorites.FirstOrDefaultAsync(x => x.UserId == userId && x.FixtureId == fixtureId, ct);
        if (existing is not null)
        {
            db.MatchFavorites.Remove(existing);
            await db.SaveChangesAsync(ct);
        }
        return await ListAsync(userId, ct);
    }

    // Dünün başı (İstanbul): gece yarısını geçen maç da listede kalsın.
    private static DateTime Since() => IstanbulTime.Now.Date.AddDays(-1);

    private static string Trim(string name) => name.Length > 200 ? name[..200] : name;

    private Task<List<int>> ListAsync(int userId, CancellationToken ct)
    {
        var since = Since();
        return db.MatchFavorites.AsNoTracking()
            .Where(x => x.UserId == userId && x.Kickoff >= since)
            .OrderBy(x => x.Kickoff)
            .Select(x => x.FixtureId)
            .ToListAsync(ct);
    }
}