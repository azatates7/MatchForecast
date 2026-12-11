using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Controllers;

/*
 * Favori maç bildirim tercihleri (giriş yapmış, misafir olmayan kullanıcı): hangi bildirimler gitsin.
 * - lineups: kadrolar açıklanınca; kickoff: maç başlayınca. İkisi de varsayılan açık.
 * - Kapatılan tür FavoriteNotificationWorker'da o kullanıcıya gönderilmez. Tercih hesaba bağlıdır (tüm cihazlar).
 */
[ApiController]
[Route("api/me/notification-settings")]
[Authorize(Policy = GuestAccess.NotGuestPolicy)]
public sealed class NotificationSettingsController(AppDbContext db) : ControllerBase
{
    public sealed record NotificationSettings(bool Lineups, bool Kickoff);

    [HttpGet]
    public async Task<ActionResult<NotificationSettings>> Get(CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        var settings = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new NotificationSettings(!u.LineupNotificationsOff, !u.KickoffNotificationsOff))
            .FirstOrDefaultAsync(ct);
        if (settings is null)
            return NotFound();

        return settings;
    }

    [HttpPut]
    public async Task<ActionResult<NotificationSettings>> Save([FromBody] NotificationSettings request, CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return NotFound();

        user.LineupNotificationsOff = !request.Lineups;
        user.KickoffNotificationsOff = !request.Kickoff;
        await db.SaveChangesAsync(ct);

        return new NotificationSettings(request.Lineups, request.Kickoff);
    }
}