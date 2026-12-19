using System.Collections.Concurrent;
using Hangfire;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Locks;
using MatchForecast.Api.Services.Push;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Maç öncesi tekil yeniden analiz (Hangfire recurring job, 5 dakikada bir tarar; Forecast:PreMatchRefresh).
 * - Kapsam: analizi olan maçlar, yani forecasts tablosunda kaydı bulunanlar (gece işi veya kullanıcı açmış). Redis'teki ✓ değil veritabanı kaydı esas alınır: maç günü tahmin önbelleği birkaç saatte dolar, ✓ kalksa da maç analiz edilmiştir.
 * - Zaman: maça Forecast:PreMatchMinutes (45) veya daha az, en az MinLead (5 dk) kaldığında. 5 dk'lık tarama nedeniyle yenileme en geç 45-40 dk arasında başlar; API kesintisinden sonra kalan süre MinLead'den fazlaysa yine yapılır.
 * - Her maç bir kez: DoneKey kilidi (6 saat; Redis, Redis yoksa veritabanı — DistributedLock). Başarısız maç tekrar denenmez (aramaya ve AI'a tekrar ödeme yapılmasın). İkisine de ulaşılamazsa yenileme yapılmaz (aynı maç her taramada tekrar üretilmesin).
 * - Üst üste binme: bir tarama sürerken gelen tarama RunningKey kilidini alamaz ve hemen çıkar (Hangfire worker'ını beklemeyle meşgul etmez; DisableConcurrentExecution bunu yapardı).
 * - Yalnızca resmi 11 ile: yenilemenin tek yeni girdisi iki takımın resmi 11'idir (API-Football). Resmi 11'e maç başına en fazla İKİ kez bakılır: pencereye girince (≈45 dk kala; FirstCheckKey ile bir kez) ve LastLineupCheckLead (30 dk) kala (DoneKey ile bir kez). İkincisinde de yoksa (kadro vermeyen lig, hazırlık maçı) maç yenilenmeden işaretlenir; mevcut tahmin kalır. Arada geçen taramalar maçı API'ye sormadan atlar.
 * - Yenileme: eksik oyuncu önbelleği silinmez, Google araması tekrarlanmaz (kadroda olmayan oyuncu zaten oynamaz).
 *   Tahmin refresh=true ile resmi 11'le üretilir; sonuç önbelleğe ve veritabanına yazılır (✓ geri gelir).
 *   Not: eksik oyuncu önbelleği (Absences:CacheMinutes) o sırada dolmuşsa tahmin üretimi aramayı yine yapar.
 * - Paralellik: aynı saatte başlayan birden fazla maç Forecast:PreMatchParallelism (2) kadar paralel işlenir. Her maç kendi DI scope'unda (DbContext iş parçacığı güvenli değil). Aynı maç için kullanıcı isteğiyle yarış ForecastService kilidiyle önlenir. Sınır, Gemini ve API-Football dakika kotalarını aşmamak içindir.
 * - Hiç maç işlenmeyen taramalar kaydedilmez; işlenenler job_runs'a (Job = "pre-match") yazılır.
 * - Tahmin değiştiyse (maç sonu favorisi ya da en olası skor; ForecastChange) maçı favorileyenlere "tahmin güncellendi" bildirimi gider (kadro bildirimi tercihine bağlı). Bildirim hatası yenilemeyi bozmaz.
 */
public sealed class PreMatchRefreshJob(
    AppDbContext db,
    IOddsProvider odds,
    DistributedLock locks,
    IServiceScopeFactory scopes,
    JobRunStore runs,
    IOptions<ForecastOptions> options,
    ILogger<PreMatchRefreshJob> logger,
    TimeProvider clock)
{
    public const string JobId = "pre-match-refresh";
    public const string Cron = "*/5 * * * *";
    public static readonly TimeSpan MinLead = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DoneTtl = TimeSpan.FromHours(6);
    public const string RunningKey = CacheKeys.PreMatchRunning;
    private static readonly TimeSpan RunningTtl = TimeSpan.FromMinutes(30);
    // Resmi 11'e ikinci ve son kez bu kadar süre kala bakılır; yoksa maç yenilenmeden bırakılır.
    public static readonly TimeSpan LastLineupCheckLead = TimeSpan.FromMinutes(30);

    public static string DoneKey(int fixtureId) => CacheKeys.PreMatchDone(fixtureId);
    public static string FirstCheckKey(int fixtureId) => CacheKeys.PreMatchFirstCheck(fixtureId);

    public static void Register(IRecurringJobManager jobs, ForecastOptions options)
    {
        if (options.PreMatchRefresh)
            jobs.AddOrUpdate<PreMatchRefreshJob>(JobId, job => job.RunAsync(CancellationToken.None), Cron,
                new RecurringJobOptions { TimeZone = IstanbulTime.Zone });
        else
            jobs.RemoveIfExists(JobId);
    }

    // Yenilenecek mi: başlamamış, bitmemiş/ertelenmemiş ve başlamasına MinLead ile PreMatchMinutes arası kalmış.
    public static bool IsDue(MatchSummary match, DateTimeOffset now, int preMatchMinutes)
    {
        if (MatchStatus.IsLive(match.Status) || MatchStatus.IsFinished(match.Status))
            return false;

        var left = match.Kickoff - now;

        return left >= MinLead && left <= TimeSpan.FromMinutes(Math.Max(1, preMatchMinutes));
    }

    // Son bakış zamanı geldi mi (≤ 30 dk kala). Öncesinde resmi 11'e yalnızca bir kez (ilk bakış) sorulur.
    public static bool IsLastLineupCheck(MatchSummary match, DateTimeOffset now) =>
        match.Kickoff - now <= LastLineupCheckLead;

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var opt = options.Value;
        if (!opt.PreMatchRefresh)
            return;

        var running = await locks.AcquireAsync(RunningKey, RunningTtl, failOpen: false, cancellationToken);
        if (!running.Acquired)
            return;

        try
        {
            await RefreshDueAsync(opt, cancellationToken);
        }
        finally
        {
            await locks.ReleaseAsync(RunningKey, running);
        }
    }

    private async Task RefreshDueAsync(ForecastOptions opt, CancellationToken cancellationToken)
    {
        var started = clock.GetLocalNow();
        var due = await DueMatchesAsync(started, opt.PreMatchMinutes, cancellationToken);
        if (due.Count == 0)
            return;

        // Günlük AI çağrı sınırı (Ai:DailyCallLimit) dolduysa maç öncesi yenileme de yapılmaz; hazır tahminler değişmeden kalır.
        await using (var limitScope = scopes.CreateAsyncScope())
        {
            if (await limitScope.ServiceProvider.GetRequiredService<ForecastService>().DailyCallLimitReachedAsync(cancellationToken))
            {
                if (logger.IsEnabled(LogLevel.Information))
                    logger.LogInformation("Pre-match refresh skipped: daily AI call limit reached ({Total} matches due).", due.Count);

                return;
            }
        }

        var generated = 0;
        var failed = new ConcurrentBag<string>();
        var changed = new ConcurrentBag<ForecastResult>();
        await Parallel.ForEachAsync(due,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(opt.PreMatchParallelism, 1, 4), CancellationToken = cancellationToken },
            async (match, token) =>
            {
                var name = $"{match.HomeTeam} – {match.AwayTeam}";
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var result = await scope.ServiceProvider.GetRequiredService<ForecastService>()
                        .GetForecastAsync(match.Id, refresh: true, token, ForecastInitiators.PreMatch);
                    Interlocked.Increment(ref generated);
                    if (result.Previous is { } previous && ForecastChange.Changed(previous, result.Outcomes))
                        changed.Add(result);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed.Add(name);
                    logger.LogWarning(ex, "Pre-match refresh failed for fixture {Id} ({Match})", match.Id, name);
                }
            });

        await NotifyChangedAsync(changed, cancellationToken);

        var run = new DailyForecastRunResponse(started, clock.GetLocalNow(), true, null, due.Count, generated, 0, failed.ToList());
        await runs.AddAsync(JobRunNames.PreMatch, run);
        logger.LogInformation("Pre-match refresh: {Total} matches, {Generated} regenerated, {Failed} failed.", due.Count, generated, failed.Count);
    }

    /*
     * Aday: forecasts tablosunda başlama saati yakın olan kayıtlar (geniş pencere; kayıttaki saat eskimiş olabilir).
     * Kesin karar maçın güncel bilgisine (API-Football, önbellekli) göre IsDue ile verilir.
     * - İlk bakış (30 dk'dan fazla kala): FirstCheckKey alınabildiyse (SET NX, maç başına bir kez) resmi 11'e bakılır; alınamadıysa (zaten bakıldı) API'ye sorulmadan atlanır.
     * - Son bakış (≤ 30 dk): önce DoneKey alınır (işlenmiş maç API'ye sorulmaz), sonra resmi 11'e bakılır.
     * Resmi 11 varsa DoneKey ile işaretlenip listeye alınır; son bakışta da yoksa işaretlenir ama listeye alınmaz.
     */
    private async Task<IReadOnlyList<MatchSummary>> DueMatchesAsync(DateTimeOffset now, int preMatchMinutes, CancellationToken cancellationToken)
    {
        var local = TimeZoneInfo.ConvertTime(now, IstanbulTime.Zone).DateTime;
        var from = local.AddHours(-1);
        var to = local.AddMinutes(Math.Max(1, preMatchMinutes) + 60);
        var ids = await db.Forecasts.AsNoTracking()
            .Where(f => f.Kickoff >= from && f.Kickoff <= to)
            .Select(f => f.FixtureId)
            .ToListAsync(cancellationToken);

        var due = new List<MatchSummary>();
        foreach (var id in ids.Distinct())
        {
            try
            {
                if (await odds.GetMatchAsync(id, cancellationToken) is not { } match || !IsDue(match, now, preMatchMinutes))
                    continue;

                if (!IsLastLineupCheck(match, now))
                {
                    if (!(await locks.AcquireAsync(FirstCheckKey(id), DoneTtl, failOpen: false, cancellationToken)).Acquired)
                        continue;

                    if (await LineupsReadyAsync(id, cancellationToken) && (await locks.AcquireAsync(DoneKey(id), DoneTtl, failOpen: false, cancellationToken)).Acquired)
                        due.Add(match);

                    continue;
                }

                if (!(await locks.AcquireAsync(DoneKey(id), DoneTtl, failOpen: false, cancellationToken)).Acquired)
                    continue;

                if (await LineupsReadyAsync(id, cancellationToken))
                    due.Add(match);
                else
                    logger.LogInformation("Pre-match refresh: no official lineups for fixture {Id} at the last check; skipped (no search).", id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Pre-match refresh: fixture {Id} could not be loaded; skipped.", id);
            }
        }

        return due;
    }

    // İki takımın resmi 11'i açıklandı mı. Hata false sayılır (ilk bakışta son bakışa kalır, son bakışta yenileme yapılmaz).
    private async Task<bool> LineupsReadyAsync(int fixtureId, CancellationToken cancellationToken)
    {
        try
        {
            return (await odds.GetLineupsAsync(fixtureId, cancellationToken))?.Count >= 2;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Pre-match refresh: lineups of fixture {Id} could not be loaded.", fixtureId);

            return false;
        }
    }

    // Tahmini değişen maçların favorileyenlerine bildirim; hata yenilemeyi bozmaz (Warning loglanır).
    private async Task NotifyChangedAsync(IReadOnlyCollection<ForecastResult> changed, CancellationToken cancellationToken)
    {
        foreach (var result in changed)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                await FavoriteNotificationWorker.NotifyForecastChangedAsync(services.GetRequiredService<AppDbContext>(),
                    services.GetRequiredService<PushNotifier>(), result.Match,
                    lang => ForecastChange.Message(result.Match, result.Previous!, result.Outcomes, lang), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Forecast change notification failed for fixture {Id}", result.Match.Id);
            }
        }
    }

}