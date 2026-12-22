package com.matchforecast.backendv2.jobs;

import java.time.Clock;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.locks.ReentrantLock;

import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.response.admin.JobProgress;
import com.matchforecast.backendv2.models.response.admin.JobRun;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.context.event.ContextClosedEvent;
import org.springframework.context.event.EventListener;
import org.springframework.stereotype.Service;

/**
 * Gece maç analizi; v1'deki DailyForecastJob.RunAsync ile aynı akış (zamanlayıcıdan bağımsız, elle de çağrılabilir).
 * - Hedef maçlar DailyForecastTargets ile seçilir; maçlar sırayla işlenir (AI'a aynı anda tek istek), bir maçın hatası diğerlerini durdurmaz.
 * - force=false: maç günü verisiyle (eksik oyuncu raporu Ready) üretilmiş tahmini olan maç atlanır; diğerleri yeniden üretilir.
 * - force=true: hepsi yeniden üretilir.
 * - Günlük AI çağrı sınırı dolduysa kalan maçlar üretilmez ("günlük AI sınırı" notuyla başarısız).
 * - Kullanıcıların günlük analiz hakkından düşmez. Özet job_run_details'e yazılır (v1'in admin paneli ve "Günün popüler maçları" okur).
 * - Uygulama kapanırken (deploy) çalışma bırakılır ve özet yazılmaz: DailyForecastCatchUp açılışta kalan maçları tamamlar.
 * - Aynı anda tek çalışma: süren çalışma varken gelen ikinci çağrı atlanır (v1'deki DisableConcurrentExecution sıraya koyar; v2'de iki çalışma arka arkaya AI maliyetini katlayacağı için atlanır).
 */
@Service
public class DailyForecastRunner {

    private static final Log LOG = LogFactory.getLog(DailyForecastRunner.class);

    private final ReentrantLock running = new ReentrantLock();
    private final ExecutorService manualRuns = Executors.newSingleThreadExecutor(runnable -> {
        Thread thread = new Thread(runnable, "daily-forecast-manual");
        thread.setDaemon(true);

        return thread;
    });
    private volatile JobProgress progress;
    private volatile boolean stopping;

    private final MatchProvider matches;
    private final ForecastService forecasts;
    private final JobRunStore runs;
    private final AiUsageStore usage;
    private final AiProperties aiProperties;
    private final Clock clock;
    private final int popularCount;
    private final int maxMatches;

    /**
     * @param matches Maç sağlayıcı
     * @param forecasts Tahmin üretimi
     * @param runs Çalışma kaydı ve popüler takımlar
     * @param usage AI kullanım kaydı (günlük çağrı sayısı)
     * @param aiProperties AI ayarları (günlük çağrı sınırı)
     * @param clock Saat
     * @param popularCount Popüler liglerden alınacak maç sayısı (v1'deki DailyForecast:PopularCount)
     * @param maxMatches Üst sınır; 0 = sınırsız (v1'deki DailyForecast:MaxMatches)
     */
    public DailyForecastRunner(MatchProvider matches, ForecastService forecasts, JobRunStore runs, AiUsageStore usage, AiProperties aiProperties,
                               Clock clock, @Value("${matchforecast.jobs.daily-forecast.popular-count:30}") int popularCount,
                               @Value("${matchforecast.jobs.daily-forecast.max-matches:40}") int maxMatches) {
        this.matches = matches;
        this.forecasts = forecasts;
        this.runs = runs;
        this.usage = usage;
        this.aiProperties = aiProperties;
        this.clock = clock;
        this.popularCount = popularCount;
        this.maxMatches = maxMatches;
    }

    /**
     * @return Süren çalışmanın ilerlemesi; çalışma yoksa null
     */
    public JobProgress progress() {
        return running.isLocked() ? progress : null;
    }

    /**
     * Elle başlatma (admin paneli): çalışma arka planda yapılır, çağıran beklemez.
     *
     * @param force Hazır tahminler de yeniden üretilsin mi
     * @param triggeredBy Başlatanın kullanıcı adı
     * @return Başka bir çalışma sürüyorsa false
     */
    public boolean startInBackground(boolean force, String triggeredBy) {
        if (running.isLocked()) {
            return false;
        }

        manualRuns.execute(() -> {
            try {
                run(force, triggeredBy);
            } catch (RuntimeException ex) {
                LOG.error("Manual daily forecast run failed.", ex);
            }
        });

        return true;
    }

    /**
     * Çalışmayı yapar.
     *
     * @param force Hazır tahminler de yeniden üretilsin mi
     * @param triggeredBy Elle başlatanın kullanıcı adı; zamanlanmış çalışmada null
     * @return Özet; başka bir çalışma sürüyorsa ya da uygulama kapandığı için yarım kaldıysa null
     */
    public JobRun run(boolean force, String triggeredBy) {
        if (!running.tryLock()) {
            LOG.warn("Daily forecast run skipped: another run is in progress.");

            return null;
        }

        OffsetDateTime started = now();
        LOG.info("Daily forecast run started. Force: " + force + ", triggered by: " + (triggeredBy == null ? "scheduler" : triggeredBy) + ".");
        try {
            LocalDate day = DailyForecastTargets.targetDay(started);
            List<MatchSummary> targets = DailyForecastTargets.select(matches.getMatches(day), day, popularCount, runs.popularTeams(), started,
                maxMatches > 0 ? maxMatches : Integer.MAX_VALUE);
            String initiatedBy = triggeredBy == null || triggeredBy.isBlank() ? "scheduler" : "scheduler:" + triggeredBy.strip();
            progress = new JobProgress(started, force, triggeredBy, targets.size(), 0, null);

            int generated = 0;
            int cached = 0;
            List<String> failed = new ArrayList<>();
            List<Integer> picked = new ArrayList<>();
            for (MatchSummary match : targets) {
                if (stopping) {
                    return interrupted(started);
                }

                String name = match.homeTeam() + " – " + match.awayTeam();
                progress = new JobProgress(started, force, triggeredBy, targets.size(), generated + cached + failed.size(), name);
                try {
                    if (!force && forecasts.hasMatchDayForecast(match.id())) {
                        cached++;
                    } else if (dailyCallLimitReached()) {
                        // Bu maç üretilmez (kullanıcı açınca ya da ertesi gün üretilir) ve seçime yazılmaz.
                        failed.add(name + " (günlük AI sınırı)");
                        continue;
                    } else {
                        forecasts.regenerate(match, initiatedBy);
                        generated++;
                    }

                    picked.add(match.id());
                } catch (RuntimeException ex) {
                    // Kapanırken bağlantılar da kapanır; bu maçın hatası gerçek bir başarısızlık değildir.
                    if (stopping) {
                        return interrupted(started);
                    }

                    failed.add(name);
                    LOG.warn("Daily forecast failed for fixture " + match.id() + " (" + name + ").", ex);
                }
            }

            // Gün içindeki yeniden çalışmada başlamış maçlar hedefe girmez; günün önceki seçimindeki maçlar "Günün popüler maçları"ndan düşmesin.
            for (Integer id : runs.latestPicked(day)) {
                if (!picked.contains(id)) {
                    picked.add(id);
                }
            }

            JobRun run = new JobRun(started, now(), force, triggeredBy, targets.size(), generated, cached, failed, picked);
            runs.add(JobRunStore.DAILY_FORECASTS, run);
            LOG.info("Daily forecasts for " + day + " (force: " + force + "): " + targets.size() + " matches, " + generated + " generated, " + cached
                + " already ready, " + failed.size() + " failed.");

            return run;
        } finally {
            progress = null;
            running.unlock();
        }
    }

    /**
     * Uygulama kapanıyor; bağlantılar kapanmadan önce haber verilir.
     */
    @EventListener(ContextClosedEvent.class)
    void stop() {
        stopping = true;
    }

    private static JobRun interrupted(OffsetDateTime started) {
        LOG.warn("Daily forecast run started at " + started + " was interrupted by shutdown.");

        return null;
    }

    private boolean dailyCallLimitReached() {
        int limit = aiProperties.dailyCallLimit();
        if (limit <= 0) {
            return false;
        }

        try {
            return usage.callsToday() >= limit;
        } catch (RuntimeException ex) {
            // Sayaç okunamazsa çağrı yapılır; AiCalls sınırı ayrıca denetler.
            return false;
        }
    }

    private OffsetDateTime now() {
        return OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
    }
}