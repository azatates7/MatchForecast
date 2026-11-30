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
 * - Çalışma saatleri admin panelinden yönetilir, günde birden fazla kez çalışabilir (DailyForecastSchedule). triggeredBy: elle başlatanın kullanıcı adı; zamanlanmış çalışmada null. İlerlemede ve son çalışma özetinde gösterilir.
 * - Tahminler normal akışla (ForecastService) üretilir; maç listesindeki "analiz edildi" işareti kendiliğinden görünür.
 * - Maçlar sırayla işlenir (AI'a aynı anda tek istek). Bir maçın hatası diğerlerini durdurmaz.
 * - Kullanıcıların günlük analiz hakkından düşmez (sistem işi).
 * - Sürerken ilerleme RunningKey'de (her maçtan sonra) tutulur. Bitince özet HistoryKey'deki listenin başına eklenir (en fazla HistorySize çalışma, 30 gün); admin paneli son 3'ünü gösterir. Kayıt Redis'te durur (veritabanında değil):
 *   Redis sıfırlanırsa geçmiş de gider; ayrıntı ve kalıcı iz için API logları (Daily forecasts for ...) kullanılır.
 */
public sealed class DailyForecastJob(
    IOddsProvider odds,
    ForecastService forecasts,
    IRedisCacheService cache,
    IOptions<DailyForecastOptions> options,
    ILogger<DailyForecastJob> logger)
{
    public const string HistoryKey = "jobs:daily-forecasts:history";
    public const int HistorySize = 10;

    // Eski sürümün yalnızca son çalışmayı tuttuğu anahtar; geçmiş boşsa okunur (JobsController), yeni kayıt yazılmaz.
    public const string LegacyLastRunKey = "jobs:daily-forecasts:last";
    public const string RunningKey = "jobs:daily-forecasts:running";

    // Çalışma bu süreden uzun sürmez; işlem çökerse "çalışıyor" işareti en geç bu sürede kendiliğinden kalkar.
    public static readonly TimeSpan RunningTtl = TimeSpan.FromHours(1);

    // Hangfire'ın otomatik tekrarı kapalı: başarısız maçlar zaten tek tek loglanır, tüm işi baştan çalıştırmak AI maliyetini katlar.
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60 * 60)]
    public async Task RunAsync(bool force, string? triggeredBy, CancellationToken ct)
    {
        var started = DateTimeOffset.Now;
        await cache.SetAsync(RunningKey, new DailyForecastProgressResponse(started, force, triggeredBy, 0, 0, null), RunningTtl);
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
                await cache.SetAsync(RunningKey, new DailyForecastProgressResponse(started, force, triggeredBy, targets.Count, done, name), RunningTtl);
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

            var run = new DailyForecastRunResponse(started, DateTimeOffset.Now, force, triggeredBy, targets.Count, generated, cached, failed);
            await AppendHistoryAsync(run);
            logger.LogInformation("Daily forecasts for {Date} (force: {Force}): {Total} matches, {Generated} generated, {Cached} already cached, {Failed} failed.",
                today, force, run.Total, generated, cached, failed.Count);
        }
        finally
        {
            await cache.RemoveAsync(RunningKey);
        }
    }

    // Çalışma özetini geçmişin başına ekler (en yeni önce, en fazla HistorySize). Tek çalışma aynı anda sürdüğü için (DisableConcurrentExecution) oku-yaz yarışı olmaz.
    private async Task AppendHistoryAsync(DailyForecastRunResponse run)
    {
        var history = await cache.GetAsync<List<DailyForecastRunResponse>>(HistoryKey) ?? [];
        history.Insert(0, run);
        await cache.SetAsync(HistoryKey, history.Take(HistorySize).ToList(), TimeSpan.FromDays(30));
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