using MatchForecast.Api.Observability;
using MatchForecast.Data.Configuration;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Push;

/*
 * Kullanıcılara bildirim: kullanıcının tüm aboneliklerine (cihazlarına) aynı bildirim, abonelik dilinde gider.
 * Geçersiz abonelikler silinir, başarılı gönderimde LastSentAt güncellenir. Dönen değer gönderilen bildirim sayısıdır.
 */
public sealed class PushNotifier(AppDbContext db, IPushSender sender)
{
    public bool Enabled => sender.Enabled;

    public async Task<int> NotifyAsync(IReadOnlyCollection<int> userIds, Func<string, PushMessage> message, CancellationToken ct)
    {
        if (!sender.Enabled || userIds.Count == 0)
            return 0;

        var subscriptions = await db.PushSubscriptions.Where(s => userIds.Contains(s.UserId)).ToListAsync(ct);
        var sent = 0;
        foreach (var subscription in subscriptions)
        {
            var text = message(subscription.Language);
            switch (await sender.SendAsync(subscription, text, ct))
            {
                case PushSendResult.Sent:
                    subscription.LastSentAt = DateTime.Now;
                    sent++;
                    AppMetrics.PushSent(text.Tag, "sent");
                    break;
                case PushSendResult.Gone:
                    db.PushSubscriptions.Remove(subscription);
                    AppMetrics.PushSent(text.Tag, "gone");
                    break;
                default:
                    AppMetrics.PushSent(text.Tag, "failed");
                    break;
            }
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }
}