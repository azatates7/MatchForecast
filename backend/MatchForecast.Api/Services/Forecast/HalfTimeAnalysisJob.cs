using Hangfire;
using MatchForecast.Api.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Common;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Devre arasında ikinci yarı analizini kendiliğinden üretir (Forecast:SecondHalf ve SecondHalfAuto; Hangfire, 3 dk'da bir).
 * - Kapsam: analizi olan (forecasts tablosunda kaydı bulunan) ve şu an devre arasında (HT) olan maçlar. Durum, günün maç
 *   listesinden okunur (canlıyken 1 dk önbellekli tek istek); maç başına ayrı API-Football isteği yapılmaz. Gece yarısını
 *   geçen maçlar için saat 03:00'e kadar önceki günün listesine de bakılır.
 * - Devre arası ~15 dk sürer; 3 dk'lık tarama her maçı birkaç kez yakalar. Her maç bir kez denenir (DoneKey, SET NX):
 *   başarısız olursa tekrar AI'a ödeme yapılmaz; kullanıcı devre arasında yine isteyebilir.
 * - Üretim ForecastService.GetSecondHalfAsync ile (aynı kurallar, aynı maç kilidi); başlatan "half-time".
 */
public sealed class HalfTimeAnalysisJob(
    AppDbContext db,
    IOddsProvider odds,
    IRedisCacheService cache,
    IServiceScopeFactory scopes,
    IOptions<ForecastOptions> options,
    ILogger<HalfTimeAnalysisJob> logger)
{
    public const string JobId = "half-time-analysis";
    public const string Cron = "*/3 * * * *";
    public const string RunningKey = "jobs:half-time:running";
    private static readonly TimeSpan RunningTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DoneTtl = TimeSpan.FromHours(6);

    public static string DoneKey(int fixtureId) => $"jobs:half-time:done:{fixtureId}";

    public static void Register(IRecurringJobManager jobs, ForecastOptions options)
    {
        if (options.SecondHalf && options.SecondHalfAuto)
            jobs.AddOrUpdate<HalfTimeAnalysisJob>(JobId, job => job.RunAsync(CancellationToken.None), Cron,
                new RecurringJobOptions { TimeZone = IstanbulTime.Zone });
        else
            jobs.RemoveIfExists(JobId);
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken ct)
    {
        var opt = options.Value;
        if (!opt.SecondHalf || !opt.SecondHalfAuto || !await cache.TryLockAsync(RunningKey, RunningTtl))
            return;
        try
        {
            foreach (var id in await HalfTimeMatchesAsync(ct))
            {
                if (!await cache.TryLockAsync(DoneKey(id), DoneTtl))
                    continue;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ForecastService>().GetSecondHalfAsync(id, ForecastInitiators.HalfTime, ct);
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
            await cache.RemoveAsync(RunningKey);
        }
    }

    // Devre arasındaki maçlardan analizi olanlar.
    private async Task<IReadOnlyList<int>> HalfTimeMatchesAsync(CancellationToken ct)
    {
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.Now, IstanbulTime.Zone);
        var days = new List<DateOnly> { DateOnly.FromDateTime(now.DateTime) };
        if (now.Hour < 3)
            days.Add(days[0].AddDays(-1));

        var halfTime = new List<int>();
        foreach (var day in days)
            halfTime.AddRange((await odds.GetMatchesAsync(day, ct))
                .Where(m => string.Equals(m.Status, "HT", StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Id));
        if (halfTime.Count == 0)
            return [];

        return await db.Forecasts.AsNoTracking().Where(f => halfTime.Contains(f.FixtureId)).Select(f => f.FixtureId).ToListAsync(ct);
    }
}