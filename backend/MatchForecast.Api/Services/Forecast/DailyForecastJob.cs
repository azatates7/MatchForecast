using Hangfire;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.ApiFootball;
using MatchForecast.Api.Services.Redis;
using MatchForecast.Api.Services.Security.Guest;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Gece maç analizi (Hangfire recurring job, DailyForecast:Cron; varsayılan her gün 00:15, İstanbul saati).
 * - Kapsam: günün tüm Türkiye Süper Lig maçları + Süper Lig dışındaki en popüler DailyForecast:PopularCount (10) maç.
 *   Popülerlik IOddsProvider.GetPopularMatchesAsync sırasıdır (büyük ligler önce, sonra başlama saati). Başlamış maçlar atlanır.
 * - Tahminler normal akışla (ForecastService) üretilir ve önbelleğe yazılır; maç listesindeki "analiz edildi" işareti
 *   (GET /api/matches/analyzed) bu kayıtlara baktığı için işaret kendiliğinden görünür. Önbellekte olan maç için AI çağrılmaz.
 * - Maçlar sırayla işlenir (AI'a aynı anda tek istek). Bir maçın hatası diğerlerini durdurmaz.
 * - Kullanıcıların günlük analiz hakkından düşmez (sistem işi); kullanıcı maçı açtığında hak yine düşer.
 * - Son çalışmanın özeti Redis'e yazılır (LastRunKey, 7 gün); admin ucu ve loglardan izlenir.
 */
public sealed class DailyForecastJob(
    IOddsProvider odds,
    ForecastService forecasts,
    IRedisCacheService cache,
    IOptions<DailyForecastOptions> options,
    ILogger<DailyForecastJob> logger)
{
    public const string RecurringJobId = "daily-forecasts";
    public const string LastRunKey = "jobs:daily-forecasts:last";

    // Hangfire'ın otomatik tekrarı kapalı: başarısız maçlar zaten tek tek loglanır, tüm işi baştan çalıştırmak AI maliyetini katlar.
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60 * 60)]
    public async Task RunAsync(CancellationToken ct)
    {
        var started = DateTimeOffset.Now;
        var today = GuestAccess.Today;
        var popularCount = Math.Max(0, options.Value.PopularCount);

        var superLig = GuestAccess.Filter(await odds.GetMatchesAsync(today, ct));
        // Süper Lig maçları da popüler listede olduğu için onların sayısı kadar fazla istenir, sonra ayıklanır.
        var popular = await odds.GetPopularMatchesAsync(today, superLig.Count + popularCount, ct);
        var targets = SelectTargets(superLig, popular, popularCount);

        int generated = 0, cached = 0;
        var failed = new List<string>();
        foreach (var match in targets)
        {
            try
            {
                if (await cache.ExistsAsync(ForecastService.CacheKey(match.Id)))
                {
                    cached++;
                    continue;
                }
                await forecasts.GetForecastAsync(match.Id, refresh: false, ct);
                generated++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add($"{match.HomeTeam} – {match.AwayTeam}");
                logger.LogWarning(ex, "Daily forecast failed for fixture {Id} ({Home} vs {Away})", match.Id, match.HomeTeam, match.AwayTeam);
            }
        }

        var run = new DailyForecastRunResponse(started, DateTimeOffset.Now, targets.Count, generated, cached, failed);
        await cache.SetAsync(LastRunKey, run, TimeSpan.FromDays(7));
        logger.LogInformation("Daily forecasts for {Date}: {Total} matches, {Generated} generated, {Cached} already cached, {Failed} failed.",
            today, run.Total, generated, cached, failed.Count);
    }

    // Süper Lig maçlarının hepsi + Süper Lig dışından ilk popularCount maç; başlamış/canlı maçlar ve tekrarlar çıkarılır.
    public static IReadOnlyList<MatchSummary> SelectTargets(IReadOnlyList<MatchSummary> superLig, IReadOnlyList<MatchSummary> popular, int popularCount)
    {
        static bool NotStarted(MatchSummary m) => !MatchStatus.IsLive(m.Status) && !MatchStatus.IsFinished(m.Status);

        return superLig.Where(NotStarted)
            .Concat(popular.Where(m => !GuestAccess.IsAllowed(m) && NotStarted(m)).Take(popularCount))
            .DistinctBy(m => m.Id)
            .ToList();
    }
}