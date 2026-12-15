using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Push;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Controllers;

/*
 * Web Push aboneliği (giriş yapmış, misafir olmayan kullanıcı).
 * - GET public-key: tarayıcının abone olurken kullandığı VAPID açık anahtarı; push kapalıysa 204 (arayüz düğmeyi gizler).
 * - PUT subscription: tarayıcının aboneliğini kaydeder (Endpoint'e göre upsert; başka hesaptaysa bu kullanıcıya geçer).
 * - DELETE subscription?endpoint=: bu tarayıcının aboneliğini siler (yalnızca kendi aboneliği).
 * - POST test: kullanıcının tüm cihazlarına deneme bildirimi; gönderilen sayısını döner.
 */
[ApiController]
[Route("api/push")]
[Authorize(Policy = GuestAccess.NotGuestPolicy)]
public sealed class PushController(AppDbContext db, IOptions<PushOptions> options) : ControllerBase
{
    private const int MaxEndpointLength = 1000;

    public sealed record PublicKeyResponse(string PublicKey);
    public sealed record SubscriptionRequest(string? Endpoint, string? P256dh, string? Auth, string? Language);
    public sealed record TestResponse(int Sent);

    [HttpGet("public-key")]
    public ActionResult<PublicKeyResponse> GetPublicKey() =>
        options.Value.Enabled ? new PublicKeyResponse(options.Value.PublicKey) : NoContent();

    [HttpPut("subscription")]
    public async Task<IActionResult> Save([FromBody] SubscriptionRequest request, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        if (!options.Value.Enabled)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T("Bildirimler kapalı.", "Notifications are disabled."));

        if (!Valid(request))
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T("Geçersiz abonelik.", "Invalid subscription."));

        var endpoint = request.Endpoint!.Trim();
        var row = await db.PushSubscriptions.FirstOrDefaultAsync(x => x.Endpoint == endpoint, cancellationToken);
        if (row is null)
        {
            row = new UserPushSubscription { Endpoint = endpoint };
            db.PushSubscriptions.Add(row);
        }

        row.UserId = userId;
        row.P256dh = request.P256dh!.Trim();
        row.Auth = request.Auth!.Trim();
        row.Language = request.Language?.StartsWith("en", StringComparison.OrdinalIgnoreCase) == true ? "en" : "tr";
        await db.SaveChangesAsync(cancellationToken);

        return NoContent();
    }

    [HttpDelete("subscription")]
    public async Task<IActionResult> Delete([FromQuery] string? endpoint, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        var key = endpoint?.Trim();
        var row = await db.PushSubscriptions.FirstOrDefaultAsync(x => x.UserId == userId && x.Endpoint == key, cancellationToken);
        if (row is not null)
        {
            db.PushSubscriptions.Remove(row);
            await db.SaveChangesAsync(cancellationToken);
        }

        return NoContent();
    }

    [HttpPost("test")]
    public async Task<ActionResult<TestResponse>> Test([FromServices] PushNotifier notifier, CancellationToken cancellationToken)
    {
        if (User.GetUserId() is not { } userId)
            return Unauthorized();

        var sent = await notifier.NotifyAsync([userId], lang => lang == "en"
            ? new PushMessage("MatchForecast", "Notifications are on. You'll be notified about your favourite matches.", "/", "test")
            : new PushMessage("MatchForecast", "Bildirimler açık. Favori maçlarınız için bildirim alacaksınız.", "/", "test"), cancellationToken);

        return new TestResponse(sent);
    }

    /*
     * Endpoint tarayıcıların push servislerinden birinin https adresi olmalı: sunucu bu adrese istek attığı için başka bir adres (iç ağ vb.) kabul edilmez. Chrome / Edge (FCM), Firefox (Mozilla), Safari (Apple), eski Edge (WNS).
     */
    private static readonly string[] PushHosts = [".googleapis.com", ".mozilla.com", ".push.apple.com", ".notify.windows.com"];

    public static bool IsPushEndpoint(string endpoint) =>
        Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
        && PushHosts.Any(h => uri.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase));

    private static bool Valid(SubscriptionRequest r) =>
        r.Endpoint is { Length: > 0 and <= MaxEndpointLength } e && IsPushEndpoint(e)
        && r.P256dh is { Length: > 0 and <= 200 }
        && r.Auth is { Length: > 0 and <= 100 };
}