using System.Net;
using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Data.Entity;
using Microsoft.Extensions.Options;
using WebPush;

namespace MatchForecast.Api.Services.Push;

/// <summary>
/// Bildirim içeriği; service worker (sw.js) bu alanları okur. Url tıklanınca açılır, Tag aynı maçın eski bildirimini değiştirir.
/// </summary>
public sealed record PushMessage(string Title, string Body, string Url, string Tag);

public enum PushSendResult
{
    Sent,
    // Abonelik artık geçersiz (404 / 410): satır silinmeli.
    Gone,
    Failed
}

public interface IPushSender
{
    bool Enabled { get; }
    Task<PushSendResult> SendAsync(UserPushSubscription subscription, PushMessage message, CancellationToken cancellationToken);
}

/*
 * VAPID imzalı Web Push gönderimi (WebPush paketi: içerik şifreleme + imza). Push kapalıysa (anahtar yok) hiçbir şey göndermez.
 * Hata fırlatmaz: 404 / 410 => Gone (abonelik silinir), diğer hatalar loglanır => Failed (bildirim düşer, tekrar denenmez).
 */
public sealed class WebPushSender(HttpClient http, IOptions<PushOptions> options, ILogger<WebPushSender> logger) : IPushSender
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private readonly WebPushClient _client = new(http);

    public bool Enabled => options.Value.Enabled;

    public async Task<PushSendResult> SendAsync(UserPushSubscription subscription, PushMessage message, CancellationToken cancellationToken)
    {
        var opt = options.Value;
        if (!opt.Enabled)
            return PushSendResult.Failed;

        var target = new PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth);
        var settings = new Dictionary<string, object>
        {
            ["vapidDetails"] = new VapidDetails(opt.Subject, opt.PublicKey, opt.PrivateKey),
            ["TTL"] = Math.Max(1, opt.TtlMinutes) * 60
        };
        try
        {
            await _client.SendNotificationAsync(target, JsonSerializer.Serialize(message, JsonOpts), settings, cancellationToken);

            return PushSendResult.Sent;
        }
        catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return PushSendResult.Gone;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Push notification could not be sent to subscription {Id}.", subscription.Id);

            return PushSendResult.Failed;
        }
    }
}