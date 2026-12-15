using System.Globalization;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Locks;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Push;

/*
 * Favori maç bildirimleri; dakikada bir tarar. Push kapalıysa (VAPID anahtarı yok) hiçbir şey yapmaz.
 * - Aday: başlamasına LineupLeadMinutes (60) kalmış ya da KickoffGraceMinutes (20) önce başlamış, bildirimi bitmemiş favoriler.
 *   Maç başına bir kez API-Football'a sorulur (önbellekli); aynı maçı favorileyen herkes aynı sonucu kullanır.
 * - Kadro: maç başlamadan resmi 11'ler (iki takım) açıklanınca "kadrolar açıklandı". Açıklanmadıysa bildirim gitmez; boş kadro 5 dk önbellekte durduğu için API'ye en fazla 5 dakikada bir sorulur. Maç başlayınca kadro bildirimi kapanır.
 * - Başlama: durum canlıya geçince "maç başladı" (başlama saatinden en geç KickoffGraceMinutes sonra; daha geç kalan bildirim gönderilmez, yalnızca işaretlenir). Bitmiş / ertelenmiş / iptal maçta ikisi de sessizce kapanır.
 * - En fazla bir kez: alanlar önce veritabanına yazılır, sonra gönderilir (gönderim başarısızsa tekrar denenmez).
 * - Birden fazla API örneği varsa aynı anda tek tarama (RunningKey kilidi; Redis ve veritabanı yoksa yine çalışır).
 * - Kullanıcı bir türü kapattıysa (bildirim tercihleri) o tür ona gönderilmez.
 * - Başlama saatinden RetentionDays gün sonra favoriler silinir.
 */
public sealed class FavoriteNotificationWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PushOptions> options,
    ILogger<FavoriteNotificationWorker> logger,
    TimeProvider clock) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RunningTtl = TimeSpan.FromMinutes(2);
    public const int RetentionDays = 2;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Favori maç bildirimleri kapalı (Push:PublicKey / Push:PrivateKey boş).");

            return;
        }

        try
        {
            using var timer = new PeriodicTimer(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await RunOnceAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Uygulama kapanıyor.
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var locks = services.GetRequiredService<DistributedLock>();
            var lease = await locks.AcquireAsync(CacheKeys.FavoriteNotifyRunning, RunningTtl, failOpen: true, cancellationToken);
            if (!lease.Acquired)
                return;

            try
            {
                var sent = await ScanAsync(services.GetRequiredService<AppDbContext>(), services.GetRequiredService<IOddsProvider>(),
                    services.GetRequiredService<PushNotifier>(), options.Value, clock.GetLocalNow(), logger, cancellationToken);
                if (sent > 0)
                    logger.LogInformation("Favori maç bildirimleri: {Sent} bildirim gönderildi.", sent);
            }
            finally
            {
                await locks.ReleaseAsync(CacheKeys.FavoriteNotifyRunning, lease);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Favori maç bildirim taraması başarısız oldu; bir dakika sonra tekrar denenecek.");
        }
    }

    private sealed record Outgoing(IReadOnlyCollection<int> UserIds, Func<string, PushMessage> Message);

    // Test edilebilsin diye zaman ve bağımlılıklar parametre. Dönüş: gönderilen bildirim sayısı (cihaz başına).
    public static async Task<int> ScanAsync(AppDbContext db, IOddsProvider odds, PushNotifier notifier, PushOptions opt,
        DateTimeOffset now, ILogger logger, CancellationToken cancellationToken)
    {
        var local = TimeZoneInfo.ConvertTime(now, IstanbulTime.Zone).DateTime;
        var expired = local.AddDays(-RetentionDays);
        db.MatchFavorites.RemoveRange(await db.MatchFavorites.Where(f => f.Kickoff < expired).ToListAsync(cancellationToken));

        var lead = TimeSpan.FromMinutes(Math.Max(1, opt.LineupLeadMinutes));
        var grace = TimeSpan.FromMinutes(Math.Max(1, opt.KickoffGraceMinutes));
        var from = local - grace;
        var to = local + lead;
        var rows = await db.MatchFavorites
            .Where(f => f.Kickoff >= from && f.Kickoff <= to && (f.LineupsNotifiedAt == null || f.KickoffNotifiedAt == null))
            .ToListAsync(cancellationToken);

        // Bildirim tercihi (NotificationSettingsController): kapatılan tür gönderilmez ama yine işaretlenir; sonradan açılınca geçmiş bir maç için bildirim gelmez. Kayıt yoksa (ör. testte) ikisi de açık sayılır.
        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var muted = await db.Users
            .Where(u => userIds.Contains(u.Id) && (u.LineupNotificationsOff || u.KickoffNotificationsOff))
            .Select(u => new { u.Id, u.LineupNotificationsOff, u.KickoffNotificationsOff })
            .ToDictionaryAsync(u => u.Id, cancellationToken);
        bool Wants(int userId, bool lineups) =>
            !muted.TryGetValue(userId, out var m) || !(lineups ? m.LineupNotificationsOff : m.KickoffNotificationsOff);

        var outgoing = new List<Outgoing>();
        foreach (var group in rows.GroupBy(r => r.FixtureId))
        {
            MatchSummary? match;
            try
            {
                match = await odds.GetMatchAsync(group.Key, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Favorite notifications: fixture {Id} could not be loaded.", group.Key);
                continue;
            }
            if (match is null)
                continue;

            var kickoff = TimeZoneInfo.ConvertTime(match.Kickoff, IstanbulTime.Zone).DateTime;
            foreach (var row in group.Where(r => r.Kickoff != kickoff))
                row.Kickoff = kickoff; // Saat değişti: sonraki taramalar yeni saate göre

            var live = MatchStatus.IsLive(match.Status);
            var over = MatchStatus.IsFinished(match.Status);
            var waitingLineups = group.Where(r => r.LineupsNotifiedAt is null).ToList();
            var waitingKickoff = group.Where(r => r.KickoffNotifiedAt is null).ToList();

            if (waitingLineups.Count > 0)
            {
                if (live || over)
                    Mark(waitingLineups, lineups: true, local);
                else if (match.Kickoff - now <= lead && await LineupsReadyAsync(odds, match.Id, logger, cancellationToken))
                {
                    Mark(waitingLineups, lineups: true, local);
                    outgoing.Add(new Outgoing(waitingLineups.Select(r => r.UserId).Where(id => Wants(id, lineups: true)).ToList(), lang => LineupsMessage(match, lang)));
                }
            }

            if (waitingKickoff.Count > 0 && (live || over))
            {
                Mark(waitingKickoff, lineups: false, local);
                if (live && now - match.Kickoff <= grace)
                    outgoing.Add(new Outgoing(waitingKickoff.Select(r => r.UserId).Where(id => Wants(id, lineups: false)).ToList(), lang => KickoffMessage(match, lang)));
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var sent = 0;
        foreach (var o in outgoing)
            sent += await notifier.NotifyAsync(o.UserIds, o.Message, cancellationToken);

        return sent;
    }

    private static void Mark(IEnumerable<MatchFavorite> rows, bool lineups, DateTime at)
    {
        foreach (var row in rows)
        {
            if (lineups)
                row.LineupsNotifiedAt = at;
            else
                row.KickoffNotifiedAt = at;
        }
    }

    private static async Task<bool> LineupsReadyAsync(IOddsProvider odds, int fixtureId, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return (await odds.GetLineupsAsync(fixtureId, cancellationToken))?.Count >= 2;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Favorite notifications: lineups of fixture {Id} could not be loaded.", fixtureId);

            return false;
        }
    }

    /// <summary>
    /// Maç öncesi yenilemede tahmin değiştiyse maçı favorileyen ve kadro bildirimini kapatmamış kullanıcılara bildirim gönderir.
    /// </summary>
    /// <remarks>
    /// Kadro bildirimiyle aynı tercihe bağlıdır (resmi 11'lerle gelen haber). Yenileme maç başına bir kez yapıldığı için bildirim de bir kez gider.
    /// </remarks>
    /// <param name="db">Veritabanı (favoriler ve bildirim tercihleri).</param>
    /// <param name="notifier">Push gönderici; push kapalıysa hiçbir şey göndermez.</param>
    /// <param name="match">Maç.</param>
    /// <param name="message">Kullanıcının diline göre bildirim.</param>
    /// <param name="cancellationToken">İptal tokenı</param>
    /// <returns>Gönderilen bildirim sayısı (cihaz başına).</returns>
    public static async Task<int> NotifyForecastChangedAsync(AppDbContext db, PushNotifier notifier, MatchSummary match,
        Func<string, PushMessage> message, CancellationToken cancellationToken)
    {
        var userIds = await db.MatchFavorites.Where(f => f.FixtureId == match.Id).Select(f => f.UserId).Distinct().ToListAsync(cancellationToken);
        if (userIds.Count == 0)
            return 0;

        var muted = await db.Users.Where(u => userIds.Contains(u.Id) && u.LineupNotificationsOff).Select(u => u.Id).ToListAsync(cancellationToken);

        return await notifier.NotifyAsync(userIds.Except(muted).ToList(), message, cancellationToken);
    }

    public static PushMessage LineupsMessage(MatchSummary match, string lang)
    {
        var time = TimeZoneInfo.ConvertTime(match.Kickoff, IstanbulTime.Zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        var teams = $"{match.HomeTeam} – {match.AwayTeam}";

        return En(lang)
            ? new PushMessage("Lineups announced", $"{teams}: starting XIs are out. Kick-off {time}.", Url(match), $"match-{match.Id}-lineups")
            : new PushMessage("Kadrolar açıklandı", $"{teams}: ilk 11'ler belli oldu. Başlama {time}.", Url(match), $"match-{match.Id}-lineups");
    }

    public static PushMessage KickoffMessage(MatchSummary match, string lang)
    {
        var teams = $"{match.HomeTeam} – {match.AwayTeam}";

        return En(lang)
            ? new PushMessage("Kick-off", $"{teams} has started.", Url(match), $"match-{match.Id}-kickoff")
            : new PushMessage("Maç başladı", $"{teams} maçı başladı.", Url(match), $"match-{match.Id}-kickoff");
    }

    private static bool En(string lang) => lang.StartsWith("en", StringComparison.OrdinalIgnoreCase);
    private static string Url(MatchSummary match) => $"/#match/{match.Id}";
}