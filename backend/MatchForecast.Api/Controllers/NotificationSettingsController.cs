using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Controllers;

/*
 * Favori maç bildirim tercihleri (giriş yapmış, misafir olmayan kullanıcı): hangi bildirimler gitsin.
 * - lineups: kadrolar açıklanınca; kickoff: maç başlayınca; goals: gol olunca; redCards: kırmızı kartta; fullTime: maç bitince. Hepsi varsayılan açık.
 * - halfTime: devre arasında; varsayılan kapalı.
 * - PUT'ta lineups ve kickoff dışındakiler boş bırakılabilir (açık kalmış eski sekme): boş olan değişmez.
 * - Kapatılan tür FavoriteNotificationWorker'da o kullanıcıya gönderilmez. Tercih hesaba bağlıdır (tüm cihazlar).
 */
[ApiController]
[Route("api/me/notification-settings")]
[Authorize(Policy = GuestAccess.NotGuestPolicy)]
public sealed class NotificationSettingsController(AppDbContext db) : ControllerBase
{
    public sealed record NotificationSettings(bool Lineups, bool Kickoff, bool? Goals = null, bool? RedCards = null, bool? HalfTime = null, bool? FullTime = null);

    [HttpGet]
    public async Task<ActionResult<NotificationSettings>> Get(CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        var settings = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new NotificationSettings(!u.LineupNotificationsOff, !u.KickoffNotificationsOff, !u.GoalNotificationsOff, !u.RedCardNotificationsOff,
                u.HalfTimeNotificationsOn, !u.FullTimeNotificationsOff))
            .FirstOrDefaultAsync(cancellationToken);
        if (settings is null)
            return NotFound();

        return settings;
    }

    [HttpPut]
    public async Task<ActionResult<NotificationSettings>> Save([FromBody] NotificationSettings request, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
            return NotFound();

        user.LineupNotificationsOff = !request.Lineups;
        user.KickoffNotificationsOff = !request.Kickoff;
        user.GoalNotificationsOff = !request.Goals ?? user.GoalNotificationsOff;
        user.RedCardNotificationsOff = !request.RedCards ?? user.RedCardNotificationsOff;
        user.HalfTimeNotificationsOn = request.HalfTime ?? user.HalfTimeNotificationsOn;
        user.FullTimeNotificationsOff = !request.FullTime ?? user.FullTimeNotificationsOff;
        await db.SaveChangesAsync(cancellationToken);

        return new NotificationSettings(request.Lineups, request.Kickoff, !user.GoalNotificationsOff, !user.RedCardNotificationsOff,
            user.HalfTimeNotificationsOn, !user.FullTimeNotificationsOff);
    }
}