using MatchForecast.Infrastructure.Redis;
using Hangfire;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Locks;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Devre arasındaki maçların ikinci yarı analizini üretir. Zamanlanmış değildir: yalnızca admin panelinden elle başlatılır (POST api/admin/jobs/half-time/run, Hangfire kuyruğu; Forecast:SecondHalf açık olmalı). Her çalışma tek tarama yapar.
 * - Kapsam: analizi olan (forecasts tablosunda kaydı bulunan) ve şu an devre arasında (HT) olan maçlar. Durum, günün maç listesinden okunur (canlıyken 1 dk önbellekli tek istek); maç başına ayrı API-Football isteği yapılmaz. Gece yarısını geçen maçlar için saat 03:00'e kadar önceki günün listesine de bakılır.
 * - Devre arası ~15 dk sürer; 3 dk'lık tarama her maçı birkaç kez yakalar. Her maç bir kez denenir (DoneKey, SET NX): başarısız olursa tekrar AI'a ödeme yapılmaz; kullanıcı devre arasında yine isteyebilir.
 * - Üretim ForecastService.GetSecondHalfAsync ile (aynı kurallar, aynı maç kilidi); başlatan "half-time".
 */
public sealed class HalfTimeAnalysisJob(
    AppDbContext db,
    IOddsProvider odds,
    DistributedLock locks,
    IServiceScopeFactory scopes,
    IOptions<ForecastOptions> options,
    ILogger<HalfTimeAnalysisJob> logger,
    TimeProvider clock)
{
    public const string JobId = "half-time-analysis";
    public const string RunningKey = CacheKeys.HalfTimeRunning;
    private static readonly TimeSpan RunningTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DoneTtl = TimeSpan.FromHours(6);

    public static string DoneKey(int fixtureId) => CacheKeys.HalfTimeDone(fixtureId);

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var opt = options.Value;
        if (!opt.SecondHalf)
            return;

        var running = await locks.AcquireAsync(RunningKey, RunningTtl, failOpen: false, cancellationToken);
        if (!running.Acquired)
            return;

        try
        {
            foreach (var id in await HalfTimeMatchesAsync(cancellationToken))
            {
                // Redis yoksa veritabanı kilidi (DistributedLock); ikisi de yoksa maç atlanır.
                if (!(await locks.AcquireAsync(DoneKey(id), DoneTtl, failOpen: false, cancellationToken)).Acquired)
                    continue;

                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ForecastService>().GetSecondHalfAsync(id, ForecastInitiators.HalfTime, cancellationToken);
                    logger.LogInformation("Second-half analysis produced for fixture {FixtureId}.", id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Second-half analysis failed for fixture {FixtureId}.", id);
                }
            }
        }
        finally
        {
            await locks.ReleaseAsync(RunningKey, running);
        }
    }

    // Devre arasındaki maçlardan analizi olanlar.
    private async Task<IReadOnlyList<int>> HalfTimeMatchesAsync(CancellationToken cancellationToken)
    {
        var now = TimeZoneInfo.ConvertTime(clock.GetLocalNow(), IstanbulTime.Zone);
        var days = new List<DateOnly> { DateOnly.FromDateTime(now.DateTime) };
        if (now.Hour < 3)
            days.Add(days[0].AddDays(-1));

        var halfTime = new List<int>();
        foreach (var day in days)
            halfTime.AddRange((await odds.GetMatchesAsync(day, cancellationToken))
                .Where(m => string.Equals(m.Status, "HT", StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Id));
        if (halfTime.Count == 0)
            return [];

        return await db.Forecasts.AsNoTracking().Where(f => halfTime.Contains(f.FixtureId)).Select(f => f.FixtureId).ToListAsync(cancellationToken);
    }
}