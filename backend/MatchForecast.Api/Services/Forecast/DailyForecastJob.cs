using Hangfire;
using MatchForecast.Common;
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
 * - Kapsam: günün tüm Türkiye Süper Lig maçları + Süper Lig dışındaki popüler liglerden DailyForecast:PopularCount (10) maç.
 *   Popüler lig listesi ve sırası PopularLeagues'tedir (ülke + lig adı; ör. Ermenistan "Premier League" sayılmaz).
 *   Önce lig sırası (Şampiyonlar Ligi, Premier League, La Liga, ...), sonra başlama saati. O gün popüler ligde yeterli maç yoksa liste kısa kalır; popüler olmayan liglerle tamamlanmaz.
 * - Yalnızca o gün (İstanbul saatiyle 00:00 ve sonrası) başlayan maçlar alınır; önceki gece ör. 23:30'da başlamış maç listede görünse bile dahil edilmez. Başlamış/bitmiş maçlar da atlanır (elle yeniden çalıştırmada dahil).
 * - force=false (zamanlanmış çalışma): önbellekte olan maç atlanır, AI çağrılmaz.
 *   force=true (admin panelinden elle): önce hedef maçların önbellekteki tahminleri silinir (listedeki ✓ hemen kalkar), sonra sırayla yeniden üretilir ve ✓ maç maç geri gelir; veritabanındaki kayıtların üzerine yazılır. Bedeli: bir maçın yeniden üretimi başarısız olursa o maçın eski tahmini de gitmiş olur (kullanıcı açınca normal akışla yeniden üretilir).
 * - Çalışma saati admin panelinden değiştirilebilir (JobsController: Hangfire'da hemen, app_settings'te kalıcı).
 * - Tahminler normal akışla (ForecastService) üretilir; maç listesindeki "analiz edildi" işareti kendiliğinden görünür.
 * - Maçlar sırayla işlenir (AI'a aynı anda tek istek). Bir maçın hatası diğerlerini durdurmaz.
 * - Kullanıcıların günlük analiz hakkından düşmez (sistem işi).
 * - Sürerken ilerleme RunningKey'de (her maçtan sonra), bitince özet LastRunKey'de (7 gün) tutulur; admin paneli ikisini gösterir.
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
    public const string RunningKey = "jobs:daily-forecasts:running";

    // Çalışma bu süreden uzun sürmez; işlem çökerse "çalışıyor" işareti en geç bu sürede kendiliğinden kalkar.
    public static readonly TimeSpan RunningTtl = TimeSpan.FromHours(1);

    // Hangfire'ın otomatik tekrarı kapalı: başarısız maçlar zaten tek tek loglanır, tüm işi baştan çalıştırmak AI maliyetini katlar.
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60 * 60)]
    public async Task RunAsync(bool force, CancellationToken ct)
    {
        var started = DateTimeOffset.Now;
        await cache.SetAsync(RunningKey, new DailyForecastProgressResponse(started, force, 0, 0, null), RunningTtl);
        try
        {
            var today = GuestAccess.Today;
            var targets = SelectTargets(await odds.GetMatchesAsync(today, ct), today, Math.Max(0, options.Value.PopularCount));

            // Elle yeniden çalıştırma: eski tahminlerin ✓ işareti yeniden üretim başlamadan kalksın.
            if (force)
                foreach (var match in targets)
                    await cache.RemoveAsync(ForecastService.CacheKey(match.Id));

            int generated = 0, cached = 0, done = 0;
            var failed = new List<string>();
            foreach (var match in targets)
            {
                var name = $"{match.HomeTeam} – {match.AwayTeam}";
                await cache.SetAsync(RunningKey, new DailyForecastProgressResponse(started, force, targets.Count, done, name), RunningTtl);
                try
                {
                    if (!force && await cache.ExistsAsync(ForecastService.CacheKey(match.Id)))
                        cached++;
                    else
                    {
                        await forecasts.GetForecastAsync(match.Id, refresh: force, ct);
                        generated++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed.Add(name);
                    logger.LogWarning(ex, "Daily forecast failed for fixture {Id} ({Match})", match.Id, name);
                }
                done++;
            }

            var run = new DailyForecastRunResponse(started, DateTimeOffset.Now, force, targets.Count, generated, cached, failed);
            await cache.SetAsync(LastRunKey, run, TimeSpan.FromDays(7));
            logger.LogInformation("Daily forecasts for {Date} (force: {Force}): {Total} matches, {Generated} generated, {Cached} already cached, {Failed} failed.",
                today, force, run.Total, generated, cached, failed.Count);
        }
        finally
        {
            await cache.RemoveAsync(RunningKey);
        }
    }

    // Panelden girilen saat (İstanbul) → her gün o saatte çalışan cron ("15 0 * * *" = 00:15).
    public static string DailyCron(TimeOnly time) => $"{time.Minute} {time.Hour} * * *";

    // "dakika saat * * *" biçimindeki cron'un saati; başka biçimdeyse (ör. günde birkaç kez) null.
    public static TimeOnly? TimeOf(string? cron)
    {
        var parts = cron?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 5 } || parts[2] != "*" || parts[3] != "*" || parts[4] != "*")
            return null;
        
        return int.TryParse(parts[0], out var minute) && int.TryParse(parts[1], out var hour)
               && minute is >= 0 and < 60 && hour is >= 0 and < 24
            ? new TimeOnly(hour, minute)
            : null;
    }

    // Süper Lig maçlarının hepsi + popüler liglerden (Süper Lig hariç) ilk popularCount maç. Yalnızca başlama saati
    // İstanbul saatiyle day günü olan ve henüz başlamamış maçlar. Sıra: Süper Lig (başlama saatine göre), sonra popüler ligler (lig sırası, sonra başlama saati).
    public static IReadOnlyList<MatchSummary> SelectTargets(IReadOnlyList<MatchSummary> all, DateOnly day, int popularCount)
    {
        var upcoming = all
            .Where(m => IstanbulTime.LocalDate(m.Kickoff) == day)
            .Where(m => !MatchStatus.IsLive(m.Status) && !MatchStatus.IsFinished(m.Status))
            .ToList();
        var superLig = upcoming.Where(GuestAccess.IsAllowed).OrderBy(m => m.Kickoff);
        var popular = upcoming
            .Where(m => !GuestAccess.IsAllowed(m) && PopularLeagues.Rank(m) is not null)
            .OrderBy(m => PopularLeagues.Rank(m))
            .ThenBy(m => m.Kickoff)
            .Take(popularCount);
        return superLig.Concat(popular).DistinctBy(m => m.Id).ToList();
    }
}