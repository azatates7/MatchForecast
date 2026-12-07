using System.Collections.Concurrent;
using Hangfire;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Locks;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Common;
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
 * - Kapsam: analizi olan maçlar, yani forecasts tablosunda kaydı bulunanlar (gece işi veya kullanıcı açmış). Redis'teki ✓
 *   değil veritabanı kaydı esas alınır: maç günü tahmin önbelleği birkaç saatte dolar, ✓ kalksa da maç analiz edilmiştir.
 * - Zaman: maça Forecast:PreMatchMinutes (60) veya daha az, en az MinLead (5 dk) kaldığında. 5 dk'lık tarama nedeniyle
 *   yenileme en geç 60-55 dk arasında başlar; API kesintisinden sonra kalan süre MinLead'den fazlaysa yine yapılır.
 * - Her maç bir kez: DoneKey kilidi (6 saat; Redis, Redis yoksa veritabanı — DistributedLock). Başarısız maç tekrar
 *   denenmez (aramaya ve AI'a tekrar ödeme yapılmasın). İkisine de ulaşılamazsa yenileme yapılmaz (aynı maç her
 *   taramada tekrar üretilmesin).
 * - Üst üste binme: bir tarama sürerken gelen tarama RunningKey kilidini alamaz ve hemen çıkar (Hangfire worker'ını
 *   beklemeyle meşgul etmez; DisableConcurrentExecution bunu yapardı).
 * - Yenileme: maç günü eksik oyuncu önbelleği silinir (eksikler, hakem, form, muhtemel 11 yeniden aranır), tahmin
 *   refresh=true ile üretilir; resmi 11 açıklandıysa prompt'a girer. Sonuç önbelleğe ve veritabanına yazılır (✓ geri gelir).
 * - Paralellik: aynı saatte başlayan birden fazla maç Forecast:PreMatchParallelism (2) kadar paralel işlenir. Her maç
 *   kendi DI scope'unda (DbContext iş parçacığı güvenli değil). Aynı maç için kullanıcı isteğiyle yarış ForecastService
 *   kilidiyle önlenir. Sınır, Gemini ve API-Football dakika kotalarını aşmamak içindir.
 * - Hiç maç işlenmeyen taramalar kaydedilmez; işlenenler job_runs'a (Job = "pre-match") yazılır.
 */
public sealed class PreMatchRefreshJob(
    AppDbContext db,
    IOddsProvider odds,
    IRedisCacheService cache,
    DistributedLock locks,
    IServiceScopeFactory scopes,
    JobRunStore runs,
    IOptions<ForecastOptions> options,
    ILogger<PreMatchRefreshJob> logger)
{
    public const string JobId = "pre-match-refresh";
    public const string Cron = "*/5 * * * *";
    public static readonly TimeSpan MinLead = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DoneTtl = TimeSpan.FromHours(6);
    public const string RunningKey = CacheKeys.PreMatchRunning;
    private static readonly TimeSpan RunningTtl = TimeSpan.FromMinutes(30);

    public static string DoneKey(int fixtureId) => CacheKeys.PreMatchDone(fixtureId);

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

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken ct)
    {
        var opt = options.Value;
        if (!opt.PreMatchRefresh)
            return;
        var running = await locks.AcquireAsync(RunningKey, RunningTtl, failOpen: false, ct);
        if (!running.Acquired)
            return;
        try
        {
            await RefreshDueAsync(opt, ct);
        }
        finally
        {
            await locks.ReleaseAsync(RunningKey, running);
        }
    }

    private async Task RefreshDueAsync(ForecastOptions opt, CancellationToken ct)
    {
        var started = DateTimeOffset.Now;
        var due = await DueMatchesAsync(started, opt.PreMatchMinutes, ct);
        if (due.Count == 0)
            return;

        var generated = 0;
        var failed = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(due,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(opt.PreMatchParallelism, 1, 4), CancellationToken = ct },
            async (match, token) =>
            {
                var name = $"{match.HomeTeam} – {match.AwayTeam}";
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await RemoveAbsencesCacheAsync(match.Id);
                    await scope.ServiceProvider.GetRequiredService<ForecastService>().GetForecastAsync(match.Id, refresh: true, token, ForecastInitiators.PreMatch);
                    Interlocked.Increment(ref generated);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed.Add(name);
                    logger.LogWarning(ex, "Pre-match refresh failed for fixture {Id} ({Match})", match.Id, name);
                }
            });

        var run = new DailyForecastRunResponse(started, DateTimeOffset.Now, true, null, due.Count, generated, 0, failed.ToList());
        await runs.AddAsync(JobRunNames.PreMatch, run);
        logger.LogInformation("Pre-match refresh: {Total} matches, {Generated} regenerated, {Failed} failed.", due.Count, generated, failed.Count);
    }

    /*
     * Aday: forecasts tablosunda başlama saati yakın olan kayıtlar (geniş pencere; kayıttaki saat eskimiş olabilir).
     * Kesin karar maçın güncel bilgisine (API-Football, önbellekli) göre IsDue ile verilir. Seçilen maç DoneKey ile hemen
     * işaretlenir (SET NX): işlenmiş ya da başka taramanın aldığı maç atlanır.
     */
    private async Task<IReadOnlyList<MatchSummary>> DueMatchesAsync(DateTimeOffset now, int preMatchMinutes, CancellationToken ct)
    {
        var local = TimeZoneInfo.ConvertTime(now, IstanbulTime.Zone).DateTime;
        var from = local.AddHours(-1);
        var to = local.AddMinutes(Math.Max(1, preMatchMinutes) + 60);
        var ids = await db.Forecasts.AsNoTracking()
            .Where(f => f.Kickoff >= from && f.Kickoff <= to)
            .Select(f => f.FixtureId)
            .ToListAsync(ct);

        var due = new List<MatchSummary>();
        foreach (var id in ids.Distinct())
        {
            try
            {
                if (await odds.GetMatchAsync(id, ct) is { } match && IsDue(match, now, preMatchMinutes)
                    && (await locks.AcquireAsync(DoneKey(id), DoneTtl, failOpen: false, ct)).Acquired)
                    due.Add(match);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Pre-match refresh: fixture {Id} could not be loaded; skipped.", id);
            }
        }
        return due;
    }

    // Redis'e ulaşılamazsa silinecek bir önbellek de okunamaz (araştırma zaten yeniden yapılır); hata yenilemeyi durdurmaz.
    private async Task RemoveAbsencesCacheAsync(int fixtureId)
    {
        try
        {
            await cache.RemoveAsync(GeminiAbsenceResearcher.MatchDayCacheKey(fixtureId));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Pre-match refresh: absences cache of fixture {Id} could not be removed.", fixtureId);
        }
    }
}