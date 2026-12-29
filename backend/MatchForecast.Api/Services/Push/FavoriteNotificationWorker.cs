using System.Globalization;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Accuracy;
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
 * - Aday: başlamasına LineupLeadMinutes (60) kalmış ya da son InPlayHours (4) saatte başlamış, maç sonu bildirimi bitmemiş favoriler. Aynı maçı favorileyen herkes aynı sonucu kullanır.
 *   Başlama saati geçen maçların hepsi tek istekte okunur (20 maça kadar; durum, skor ve olaylar), başlamamış maç önbellekli maç bilgisinden.
 * - Kadro: maç başlamadan resmi 11'ler (iki takım) açıklanınca "kadrolar açıklandı". Açıklanmadıysa bildirim gitmez; boş kadro 5 dk önbellekte durduğu için API'ye en fazla 5 dakikada bir sorulur. Maç başlayınca kadro bildirimi kapanır.
 * - Başlama: durum canlıya geçince "maç başladı" (başlama saatinden en geç KickoffGraceMinutes sonra; daha geç kalan bildirim gönderilmez, yalnızca işaretlenir). Bitmiş / ertelenmiş / iptal maçta ikisi de sessizce kapanır.
 * - Gol / kırmızı kart: favoride kayıtlı son skor ve kart sayısıyla karşılaştırılır. Maç sürerken eklenen favoride ilk tarama yalnızca güncel değeri yazar, eski olaylar bildirilmez. Skor geri düşerse (VAR) "gol iptal" gider.
 * - Devre arası: durum HT iken; ikinci yarı başladıysa sessizce kapanır. Maç sonu: FT / AET / PEN, varsa maç öncesi tahminin sonucuyla.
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
    public const int InPlayHours = 4; // Uzatma, penaltılar ve geç başlama dahil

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

    // Kullanıcının açık tuttuğu türler (NotificationSettingsController). Kayıt yoksa (ör. testte) varsayılan: devre arası dışında hepsi açık.
    private sealed record Wanted(bool Lineups = true, bool Kickoff = true, bool Goals = true, bool RedCards = true, bool HalfTime = false, bool FullTime = true);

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
        var from = local.AddHours(-InPlayHours);
        var to = local + lead;
        var rows = await db.MatchFavorites
            .Where(f => f.Kickoff >= from && f.Kickoff <= to && f.FullTimeNotifiedAt == null)
            .ToListAsync(cancellationToken);

        // Bildirim tercihi (NotificationSettingsController): kapatılan tür gönderilmez ama yine işaretlenir; sonradan açılınca geçmiş bir maç için bildirim gelmez.
        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var settings = await db.Users
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                Wanted = new Wanted(!u.LineupNotificationsOff, !u.KickoffNotificationsOff, !u.GoalNotificationsOff, !u.RedCardNotificationsOff,
                    u.HalfTimeNotificationsOn, !u.FullTimeNotificationsOff)
            })
            .ToDictionaryAsync(u => u.Id, u => u.Wanted, cancellationToken);
        var defaults = new Wanted();

        var outgoing = new List<Outgoing>();
        void Queue(IEnumerable<MatchFavorite> favorites, Func<Wanted, bool> wants, Func<string, PushMessage> message)
        {
            var ids = favorites.Select(r => r.UserId).Where(id => wants(settings.GetValueOrDefault(id, defaults))).ToList();
            if (ids.Count > 0)
                outgoing.Add(new Outgoing(ids, message));
        }

        var snapshots = await LoadSnapshotsAsync(odds, rows.Where(r => r.Kickoff <= local).Select(r => r.FixtureId).Distinct().ToList(), logger, cancellationToken);
        foreach (var group in rows.GroupBy(r => r.FixtureId))
        {
            var snapshot = snapshots.GetValueOrDefault(group.Key);
            MatchSummary? match;
            try
            {
                match = snapshot?.Match ?? await odds.GetMatchAsync(group.Key, cancellationToken);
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
                    Queue(waitingLineups, w => w.Lineups, lang => LineupsMessage(match, lang));
                }
            }

            if (waitingKickoff.Count > 0 && (live || over))
            {
                Mark(waitingKickoff, lineups: false, local);
                if (live && now - match.Kickoff <= grace)
                    Queue(waitingKickoff, w => w.Kickoff, lang => KickoffMessage(match, lang));
            }

            if (!live && !over)
            {
                // Başlamadan görülen favori 0-0'dan sayılır; ilk dakikadaki gol de bildirilir.
                foreach (var row in group.Where(r => r.LiveHomeGoals is null))
                    (row.LiveHomeGoals, row.LiveAwayGoals, row.LiveRedCards) = (0, 0, 0);
                continue;
            }

            QueueScoreChanges(snapshot ?? new LiveSnapshot(match, []), group.ToList(), Queue);
            if (snapshot is not null)
                QueueRedCards(snapshot, group.ToList(), Queue);

            QueueHalfTime(match, group.ToList(), local, Queue);

            if (over)
            {
                foreach (var row in group)
                    row.FullTimeNotifiedAt = local;
                if (Played(match))
                {
                    var settlement = await LoadSettlementAsync(db, match, logger, cancellationToken);
                    Queue(group, w => w.FullTime, lang => LiveMatchNotifications.FullTime(match, settlement, lang));
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var sent = 0;
        foreach (var o in outgoing)
            sent += await notifier.NotifyAsync(o.UserIds, o.Message, cancellationToken);

        return sent;
    }

    // Gol ve iptal edilen gol; favoriler farklı zamanda eklenmiş olabileceği için her biri kendi kayıtlı değeriyle karşılaştırılır.
    private static void QueueScoreChanges(LiveSnapshot live, List<MatchFavorite> favorites, Action<IEnumerable<MatchFavorite>, Func<Wanted, bool>, Func<string, PushMessage>> queue)
    {
        var match = live.Match;
        if (match.HomeGoals is { } home && match.AwayGoals is { } away)
        {
            foreach (var same in favorites.GroupBy(r => (Home: r.LiveHomeGoals, Away: r.LiveAwayGoals)).ToList())
            {
                foreach (var row in same)
                    (row.LiveHomeGoals, row.LiveAwayGoals) = (home, away);
                if (same.Key is not { Home: { } oldHome, Away: { } oldAway })
                    continue;

                if (home > oldHome || away > oldAway)
                    queue(same, w => w.Goals, lang => LiveMatchNotifications.Goal(live, oldHome + oldAway, lang));
                else if (home < oldHome || away < oldAway)
                    queue(same, w => w.Goals, lang => LiveMatchNotifications.GoalCancelled(match, lang));
            }
        }
    }

    // Olay listesi sonradan boş gelirse (kaynak vermedi) kayıtlı sayı değişmez ki aynı kart iki kez bildirilmesin.
    private static void QueueRedCards(LiveSnapshot live, List<MatchFavorite> favorites, Action<IEnumerable<MatchFavorite>, Func<Wanted, bool>, Func<string, PushMessage>> queue)
    {
        if (live.Events.Count == 0)
        {
            foreach (var row in favorites)
                row.LiveRedCards ??= 0;

            return;
        }

        var cards = LiveMatchNotifications.RedCards(live.Events);
        foreach (var same in favorites.GroupBy(r => r.LiveRedCards).ToList())
        {
            foreach (var row in same)
                row.LiveRedCards = cards.Count;
            if (same.Key is not { } known)
                continue;

            for (var i = known; i < cards.Count; i++)
            {
                var (card, number) = (cards[i], i + 1);
                queue(same, w => w.RedCards, lang => LiveMatchNotifications.RedCard(live.Match, card, number, lang));
            }
        }
    }

    private static void QueueHalfTime(MatchSummary match, List<MatchFavorite> favorites, DateTime at,
        Action<IEnumerable<MatchFavorite>, Func<Wanted, bool>, Func<string, PushMessage>> queue)
    {
        // İlk yarı sürüyor ya da maç durdu (SUSP / INT): devre arası henüz gelmemiş olabilir.
        if (match.Status.ToUpperInvariant() is "1H" or "LIVE" or "SUSP" or "INT")
            return;

        var waiting = favorites.Where(r => r.HalfTimeNotifiedAt is null).ToList();
        foreach (var row in waiting)
            row.HalfTimeNotifiedAt = at;
        if (string.Equals(match.Status, "HT", StringComparison.OrdinalIgnoreCase))
            queue(waiting, w => w.HalfTime, lang => LiveMatchNotifications.HalfTime(match, lang));
    }

    // Sahada tamamlanmış maç; hükmen, iptal, yarıda kalan ve ertelenen maçta "maç bitti" gitmez.
    private static bool Played(MatchSummary match) =>
        match.Status.ToUpperInvariant() is "FT" or "AET" or "PEN" && match.HomeGoals is not null && match.AwayGoals is not null;

    // Toplu okuma başarısız olursa boş döner: maçlar önbellekli maç bilgisinden okunur, bir dakika sonra yeniden denenir.
    private static async Task<Dictionary<int, LiveSnapshot>> LoadSnapshotsAsync(IOddsProvider odds, List<int> fixtureIds, ILogger logger, CancellationToken cancellationToken)
    {
        if (fixtureIds.Count == 0)
            return [];

        try
        {
            return (await odds.GetLiveSnapshotsAsync(fixtureIds, cancellationToken) ?? []).ToDictionary(s => s.Match.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Favorite notifications: {Count} live fixtures could not be loaded together.", fixtureIds.Count);

            return [];
        }
    }

    private static async Task<MatchSettlementResponse?> LoadSettlementAsync(AppDbContext db, MatchSummary match, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            return await ForecastSettlement.LoadAsync(db, match, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Favorite notifications: forecast result of fixture {Id} could not be loaded.", match.Id);

            return null;
        }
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

        return new PushMessage(PushLanguage.T(lang, "Kadrolar açıklandı", "Lineups announced", "Aufstellungen sind da"),
            PushLanguage.T(lang, $"{teams}: ilk 11'ler belli oldu. Başlama {time}.", $"{teams}: starting XIs are out. Kick-off {time}.",
                $"{teams}: Die Startelf steht fest. Anpfiff {time}."), Url(match), $"match-{match.Id}-lineups");
    }

    public static PushMessage KickoffMessage(MatchSummary match, string lang)
    {
        var teams = $"{match.HomeTeam} – {match.AwayTeam}";

        return new PushMessage(PushLanguage.T(lang, "Maç başladı", "Kick-off", "Anpfiff"),
            PushLanguage.T(lang, $"{teams} maçı başladı.", $"{teams} has started.", $"{teams} hat begonnen."), Url(match), $"match-{match.Id}-kickoff");
    }

    private static string Url(MatchSummary match) => $"/match/{match.Id}";
}