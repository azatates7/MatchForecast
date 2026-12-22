using Hangfire;
using MatchForecast.Common.Extensions;
using MatchForecast.Api.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Gece maç analizi (Hangfire recurring job; çalışma saatleri panelden, varsayılan her gün 23:45, İstanbul saati).
 * - Hedef gün (MatchDay.Target): 23:00'ten sonraki çalışma ERTESİ günün maçlarını hazırlar (23:45 => yarın), önceki çalışmalar (elle dahil) bugünü. Bugünün seçimi ve önbelleği 00:00'a kadar dokunulmadan kalır; yeni seçim ertesi günün listesidir (JobRunStore.LatestPickedAsync penceresi).
 * - Ortak maç: hedef maçın önbellekte daha önceki bir tahmini varsa (ör. kullanıcı açtığı için maçtan önceki günün ön bilgisiyle üretilmiş) ve maç günü araması (Ready) ile üretilmemişse silinip maç günü verisiyle yeniden üretilir.
 * - Kapsam: günün tüm Türkiye Süper Lig ve Türkiye Kupası maçları + bunlar dışındaki popüler liglerden DailyForecast:PopularCount (20) maç.
 *   popular_teams tablosundaki takımların maçları da (hazırlık hariç) lig ne olursa olsun alınır, kontenjana sayılmaz.
 *   Tablo her çalışmada okunur; panelden eklenen takım bir sonraki çalışmada geçerlidir.
 *   Popüler lig listesi ve sırası PopularLeagues'tedir (ülke + lig adı; ör. Ermenistan "Premier League" sayılmaz).
 *   Önce lig sırası (Şampiyonlar Ligi, Premier League, La Liga, ...), sonra başlama saati. O gün popüler ligde yeterli maç yoksa liste kısa kalır; popüler olmayan liglerle tamamlanmaz.
 * - Üst sınır: DailyForecast:MaxMatches (40) maçtan fazlası alınmaz (Süper Lig / Türkiye Kupası / popüler takım önce, popüler ligler lig sırasıyla sonra kesilir).
 * - Günlük AI çağrı sınırı (Ai:DailyCallLimit) dolduysa kalan maçlar üretilmez; çalışma özetinde "günlük AI sınırı" notuyla başarısız görünür.
 * - Yalnızca o gün (İstanbul saatiyle 00:00 ve sonrası) başlayan maçlar alınır; önceki gece ör. 23:30'da başlamış maç listede görünse bile dahil edilmez. Başlamış/bitmiş maçlar da atlanır (elle yeniden çalıştırmada dahil).
 * - force=false (zamanlanmış çalışma): önbellekte olan maç atlanır, AI çağrılmaz.
 *   force=true (admin panelinden elle): önce hedef maçların önbellekteki tahminleri silinir (listedeki ✓ hemen kalkar), sonra sırayla yeniden üretilir ve ✓ maç maç geri gelir; veritabanındaki kayıtların üzerine yazılır. Bedeli: bir maçın yeniden üretimi başarısız olursa o maçın eski tahmini de gitmiş olur (kullanıcı açınca normal akışla yeniden üretilir).
 * - Çalışma saatleri admin panelinden yönetilir, günde birden fazla kez çalışabilir (DailyForecastSchedule).
 * - triggeredBy: elle başlatanın kullanıcı adı; zamanlanmış çalışmada null. İlerlemede ve son çalışma özetinde gösterilir.
 * - Tahminler normal akışla (ForecastService) üretilir; maç listesindeki "analiz edildi" işareti kendiliğinden görünür.
 * - Maçlar sırayla işlenir (AI'a aynı anda tek istek). Bir maçın hatası diğerlerini durdurmaz.
 * - Kullanıcıların günlük analiz hakkından düşmez (sistem işi).
 * - Başarıyla hazırlanan (üretilen ya da önbellekte olan) maçların numaraları çalışma kaydına yazılır (FixtureIds); maç listesindeki "Günün popüler maçları" yalnızca o günün SON çalışmasındaki maçları gösterir. Önbellekteki diğer tahminler (kullanıcıların açtığı maçlar) korunur ve ✓ ile görünür ama bu listeye girmez.
 * - Sürerken ilerleme RunningKey'de (Redis, her maçtan sonra) tutulur. Bitince özet veritabanına (job_runs, JobRunStore) yazılır; admin paneli son 3'ünü gösterir. Redis sıfırlansa da geçmiş kaybolmaz.
 * - Başlangıç ve yarıda kesilme (ör. çalışırken dağıtım) loglanır: aynı günün iki kez üretilmesi (AI maliyeti) nedeni log'dan görülebilsin.
 */
public sealed class DailyForecastJob(
    IOddsProvider odds,
    ForecastService forecasts,
    IRedisCacheService cache,
    JobRunStore runs,
    AppDbContext db,
    IOptions<DailyForecastOptions> options,
    ILogger<DailyForecastJob> logger,
    TimeProvider clock)
{
    // Önceki sürümlerin Redis'teki geçmişi; job_runs tablosu boşken geçiş için okunur (JobsController), artık yazılmaz.
    public const string HistoryKey = CacheKeys.DailyForecastHistory;
    public const string LegacyLastRunKey = CacheKeys.DailyForecastLegacyLastRun;
    public const string RunningKey = CacheKeys.DailyForecastRunning;

    // Çalışma bu süreden uzun sürmez; işlem çökerse "çalışıyor" işareti en geç bu sürede kendiliğinden kalkar.
    public static readonly TimeSpan RunningTtl = TimeSpan.FromHours(1);

    // Hangfire'ın otomatik tekrarı kapalı: başarısız maçlar zaten tek tek loglanır, tüm işi baştan çalıştırmak AI maliyetini katlar.
    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60 * 60)]
    public async Task RunAsync(bool force, string? triggeredBy, CancellationToken cancellationToken)
    {
        var started = clock.GetLocalNow();
        await cache.SetAsync(RunningKey, new DailyForecastProgressResponse(started, force, triggeredBy, 0, 0, null), RunningTtl);
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("Daily forecast run started. Force: {Force}, triggered by: {TriggeredBy}.", force, triggeredBy ?? "scheduler");

        try
        {
            var today = MatchDay.Target(clock.GetUtcNow());
            var popularTeams = (await db.PopularTeams.AsNoTracking().Select(x => x.TeamId).ToListAsync(cancellationToken)).ToHashSet();
            var targets = SelectTargets(await odds.GetMatchesAsync(today, cancellationToken), today, Math.Max(0, options.Value.PopularCount),
                popularTeams, clock.GetLocalNow(), options.Value.MaxMatches > 0 ? options.Value.MaxMatches : int.MaxValue);

            // Elle yeniden çalıştırma: eski tahminlerin ✓ işareti yeniden üretim başlamadan kalksın.
            if (force)
                foreach (var match in targets)
                    await cache.RemoveAsync(ForecastService.CacheKey(match.Id));

            int generated = 0, cached = 0, done = 0;
            var failed = new List<string>();
            var picked = new List<int>();
            foreach (var match in targets)
            {
                var name = $"{match.HomeTeam} – {match.AwayTeam}";
                await cache.SetAsync(RunningKey, new DailyForecastProgressResponse(started, force, triggeredBy, targets.Count, done, name), RunningTtl);
                try
                {
                    if (!force && await IsMatchDayForecastCachedAsync(match.Id))
                        cached++;
                    else if (await forecasts.DailyCallLimitReachedAsync(cancellationToken))
                    {
                        // Günlük AI çağrı sınırı doldu: bu maç üretilmez (kullanıcı açınca ya da ertesi gün üretilir) ve seçime yazılmaz.
                        failed.Add($"{name} (günlük AI sınırı)");
                        done++;
                        continue;
                    }
                    else
                    {
                        await forecasts.GetForecastAsync(match.Id, refresh: force, cancellationToken,
                            ForecastInitiators.SchedulerRun(triggeredBy));
                        generated++;
                    }

                    picked.Add(match.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed.Add(name);
                    logger.LogWarning(ex, "Daily forecast failed for fixture {Id} ({Match})", match.Id, name);
                }
                done++;
            }

            /*
             * Gün içinde yeniden çalışmada başlamış / bitmiş maçlar hedefe girmez; günün önceki seçimindeki bu maçlar "Günün popüler maçları"ndan düşmesin diye korunur (sonra eklenir). Artık uygun olmayanları (listeden çıkarılan lig / takım) okuma tarafı süzer (MatchesController.PickedAsync).
             */
            var earlier = await runs.LatestPickedAsync(today, cancellationToken);
            picked.AddRange(earlier.Where(id => !picked.Contains(id)));

            var run = new DailyForecastRunResponse(started, clock.GetLocalNow(), force, triggeredBy, targets.Count, generated, cached, failed, picked);
            await runs.AddAsync(JobRunNames.DailyForecasts, run);
            logger.LogInformation("Daily forecasts for {Date} (force: {Force}): {Total} matches, {Generated} generated, {Cached} already cached, {Failed} failed.",
                today, force, run.Total, generated, cached, failed.Count);
        }
        catch (OperationCanceledException)
        {
            // Dağıtım ya da yeniden başlatma işi yarıda keser; özet satırı yazılmayacağı için iz burada bırakılır.
            logger.LogWarning("Daily forecast run was interrupted. Force: {Force}, triggered by: {TriggeredBy}.", force, triggeredBy ?? "scheduler");
            throw;
        }
        finally
        {
            await cache.RemoveAsync(RunningKey);
        }
    }

    /*
     * Önbellekte maç günü verisiyle (eksik oyuncu raporu Ready) üretilmiş tahmin var mı. Yoksa ve eski bir tahmin (ön bilgi / eksiksiz) duruyorsa silinir: maç günü araması ve resmi kadro bilgisiyle yeniden üretilir (ortak maç).
     * Önbellek okunamazsa (Redis hatası) yok sayılır, tahmin üretilir.
     */
    private async Task<bool> IsMatchDayForecastCachedAsync(int fixtureId)
    {
        var key = ForecastService.CacheKey(fixtureId);
        var existing = await cache.GetAsync<ForecastResult>(key);
        if (existing is null)
            return false;

        if (existing.Absences?.State == AbsenceReport.Ready)
            return true;

        await cache.RemoveAsync(key);
        logger.LogInformation("Daily forecast: earlier forecast of fixture {Id} (absences: {State}) replaced with match-day data.",
            fixtureId, existing.Absences?.State ?? "none");

        return false;
    }

    // Süper Lig ve Türkiye Kupası maçlarının hepsi + popüler liglerden (bunlar hariç) ilk popularCount maç. Yalnızca başlama saati İstanbul saatiyle day günü olan ve henüz başlamamış maçlar. Sıra: Süper Lig ve kupa (başlama saatine göre), sonra popüler ligler (lig sırası, sonra başlama saati).
    public static IReadOnlyList<MatchSummary> SelectTargets(IReadOnlyList<MatchSummary> all, DateOnly day, int popularCount,
        IReadOnlySet<int>? popularTeams = null, DateTimeOffset? now = null, int maxMatches = int.MaxValue)
    {
        /*
         * Analizi hâlâ açık maçlar alınır: başlamamış maçlar ve devam eden maçlar (60. dakikaya kadar, devre arası dahil).
         * Biten, iptal edilen, kesilen ya da 60. dakikayı geçen maç alınmaz (ForecastService.ClosedReason, ekrandaki kuralla aynı). now verilmezse yalnızca duruma bakılır (başlama anındaki gibi değerlendirilir).
         */
        var upcoming = all
            .Where(m => IstanbulTime.LocalDate(m.Kickoff) == day)
            .Where(m => ForecastService.ClosedReason(m, now ?? m.Kickoff) is null)
            .ToList();
        bool Domestic(MatchSummary m) => IsDomestic(m, popularTeams);
        var superLig = upcoming.Where(Domestic).OrderBy(m => m.Kickoff);
        var popular = upcoming
            .Where(m => !Domestic(m) && PopularLeagues.Rank(m) is not null)
            .OrderBy(m => PopularLeagues.Rank(m))
            .ThenBy(m => m.Kickoff)
            .Take(popularCount);

        // Kontenjansız maçlar önce gelir: üst sınır aşılırsa kesilen önce popüler liglerin son sıradaki maçları olur.
        return superLig.Concat(popular).DistinctBy(m => m.Id).Take(Math.Max(0, maxMatches)).ToList();
    }

    /*
     * Kontenjansız alınan maç: Süper Lig, Türkiye Kupası ya da popüler takımın maçı (lig popüler olmasa da; hazırlık maçı hariç). Popüler takımlar kontenjana sayılmaz, Süper Lig gibi saat sırasıyla alınır.
     */
    public static bool IsDomestic(MatchSummary m, IReadOnlySet<int>? popularTeams) =>
        GuestAccess.IsAllowed(m) || PopularLeagues.IsTurkishCup(m) || HasPopularTeam(m, popularTeams);

    /*
     * Günün (İstanbul saatiyle) kontenjansız maçları, başlama saatine göre; durumdan bağımsız (başlamamış, devam eden, biten).
     * "Günün popüler maçları"na seçimde olmasalar da eklenir (MatchesController.PickedAsync): gece işi başlamış maçı hedeflemez, tahmini üretilemeyen maç da seçime yazılmaz.
     */
    public static IEnumerable<MatchSummary> DomesticOfDay(IEnumerable<MatchSummary> matches, DateOnly day, IReadOnlySet<int>? popularTeams) =>
        matches.Where(m => IstanbulTime.LocalDate(m.Kickoff) == day && IsDomestic(m, popularTeams)).OrderBy(m => m.Kickoff);

    /*
     * Gece yarısını geçip hâlâ süren dünkü maçlar (MatchDay.WithCarryOverAsync listenin başına ekler), popülerlik şartını (IsEligible) sağlayanlar. "Günün popüler maçları"na dünün seçiminde olmasalar da eklenir: kontenjan dışında kalmış popüler lig maçı ya da tahmini üretilemediği için seçime yazılmamış Süper Lig maçı da ertesi gün listeden düşmesin.
     */
    public static IEnumerable<MatchSummary> CarriedOverOfDay(IEnumerable<MatchSummary> matches, DateOnly day, IReadOnlySet<int>? popularTeams) =>
        matches.Where(m => IstanbulTime.LocalDate(m.Kickoff) < day && IsEligible(m, popularTeams));

    // Maçta PopularTeams'ten bir takım var (hazırlık maçları hariç). Öne çıkan kartlarda bu maçlar öncelikli.
    public static bool HasPopularTeam(MatchSummary m, IReadOnlySet<int>? popularTeams) =>
        popularTeams is { Count: > 0 }
        && (m.HomeTeamId is { } h && popularTeams.Contains(h) || m.AwayTeamId is { } a && popularTeams.Contains(a))
        && !m.League.Contains("Friendlies", StringComparison.OrdinalIgnoreCase);

    /*
     * Maç bugünkü kurallarla gece işine girebilir mi (kontenjan hariç): kontenjansız maç ya da PopularLeagues'te olan lig.
     * Kayıtlı seçim okunurken kullanılır: PopularLeagues'ten çıkarılan lig ya da listeden silinen popüler takımın maçı, iş yeniden çalışmadan "Günün popüler maçları" ve öne çıkan maçlardan düşer.
     */
    public static bool IsEligible(MatchSummary m, IReadOnlySet<int>? popularTeams) =>
        IsDomestic(m, popularTeams) || PopularLeagues.Rank(m) is not null;
}