package com.matchforecast.backendv2.jobs;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;

import com.matchforecast.backendv2.ai.AiCalls;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.favorites.FavoriteNotifications;
import com.matchforecast.backendv2.forecasts.ForecastChange;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.locks.DistributedLock;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.response.admin.JobRun;
import com.matchforecast.backendv2.referees.LineupPages;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * Maç öncesi yenileme; v1'deki PreMatchRefreshJob ile aynı kurallar, 5 dakikada bir tarar.
 * - Kapsam: forecasts tablosunda kaydı olan, başlamasına Forecast__PreMatchMinutes (45) ile 5 dakika arası kalmış maçlar.
 * - Yalnızca iki takımın resmi 11'i açıklanınca, maç başına bir kez (6 saatlik işaret; v1 ile ortak anahtar).
 * - Yenileme hata verirse işaret kaldırılır; maç, başlamasına 5 dakika kalana kadar sonraki taramalarda yeniden denenir.
 * - Günlük AI sınırı dolduysa hiçbir maç yenilenmez; işaretleri kaldırılır, sınır açılırsa sonraki taramada denenir.
 * - Aynı anda Forecast__PreMatchParallelism (2, en fazla 4) maç işlenir.
 * - Çalışma job_run_details'e "pre-match" adıyla yazılır; maç işlenmeyen tarama yazılmaz.
 * - Tahmin değiştiyse favorileyenlere bildirim gider; bildirim hatası yenilemeyi bozmaz.
 */
@Component
public class PreMatchRefreshTask implements BackgroundTask {

    static final Duration MIN_LEAD = Duration.ofMinutes(5);

    private static final Duration RUNNING_TTL = Duration.ofMinutes(30);
    private static final Duration DONE_TTL = Duration.ofHours(6);
    private static final Log LOG = LogFactory.getLog(PreMatchRefreshTask.class);

    private final JdbcClient jdbc;
    private final MatchProvider matches;
    private final MatchDataProvider data;
    private final LineupPages lineupPages;
    private final ForecastService forecasts;
    private final AiCalls ai;
    private final FavoriteNotifications notifications;
    private final DistributedLock locks;
    private final JobRunStore runs;
    private final Clock clock;
    private final boolean enabled;
    private final int preMatchMinutes;
    private final int parallelism;

    /**
     * @param jdbc JDBC istemcisi
     * @param matches Maç sağlayıcı
     * @param data Resmi 11'ler
     * @param lineupPages API-Football vermediyse TFF'nin resmi 11'leri
     * @param forecasts Tahmin üretimi
     * @param ai AI çağrıları (günlük sınır)
     * @param notifications Favori bildirimleri
     * @param locks Örnekler arası kilit
     * @param runs Çalışma kaydı
     * @param clock Saat
     * @param jobs İş ayarları
     * @param refreshEnabled V1'deki Forecast:PreMatchRefresh
     * @param preMatchMinutes Yenilemenin başladığı zaman (maça kalan dakika)
     * @param parallelism Aynı anda işlenen maç sayısı
     */
    public PreMatchRefreshTask(JdbcClient jdbc, MatchProvider matches, MatchDataProvider data, LineupPages lineupPages, ForecastService forecasts, AiCalls ai,
                               FavoriteNotifications notifications, DistributedLock locks, JobRunStore runs, Clock clock, JobsProperties jobs,
                               @Value("${matchforecast.forecast.pre-match-refresh:true}") boolean refreshEnabled,
                               @Value("${matchforecast.forecast.pre-match-minutes:45}") int preMatchMinutes,
                               @Value("${matchforecast.forecast.pre-match-parallelism:2}") int parallelism) {
        this.jdbc = jdbc;
        this.matches = matches;
        this.data = data;
        this.lineupPages = lineupPages;
        this.forecasts = forecasts;
        this.ai = ai;
        this.notifications = notifications;
        this.locks = locks;
        this.runs = runs;
        this.clock = clock;
        this.enabled = jobs.preMatch() && refreshEnabled;
        this.preMatchMinutes = Math.max(1, preMatchMinutes);
        this.parallelism = Math.max(1, Math.min(4, parallelism));
    }

    @Override
    public String name() {
        return "pre-match-refresh";
    }

    @Override
    public boolean enabled() {
        return enabled;
    }

    @Override
    public Duration startDelay() {
        return Duration.ofMinutes(1);
    }

    @Override
    public Duration interval() {
        return Duration.ofMinutes(5);
    }

    @Override
    public void runOnce() {
        DistributedLock.Lease lease = locks.acquire(V1Keys.PRE_MATCH_RUNNING, RUNNING_TTL, false);
        if (!lease.acquired()) {
            return;
        }

        try {
            refreshDue();
        } finally {
            locks.release(V1Keys.PRE_MATCH_RUNNING, lease);
        }
    }

    /**
     * @param match Maç
     * @param now Şimdi
     * @param preMatchMinutes Yenilemenin başladığı zaman (maça kalan dakika)
     * @return Başlamamış, bitmemiş ve başlamasına 5 ile preMatchMinutes dakika arası kalmışsa true
     */
    static boolean isDue(MatchSummary match, OffsetDateTime now, int preMatchMinutes) {
        if (MatchStatus.isLive(match.status()) || MatchStatus.isFinished(match.status())) {
            return false;
        }

        Duration left = Duration.between(now, match.kickoff());

        return left.compareTo(MIN_LEAD) >= 0 && left.compareTo(Duration.ofMinutes(preMatchMinutes)) <= 0;
    }

    /**
     * @param match Yenilenecek maç
     * @param lease "Yenilendi" işareti; yenileme yapılamazsa kaldırılır
     */
    private record DueMatch(MatchSummary match, DistributedLock.Lease lease) {
    }

    private void refreshDue() {
        OffsetDateTime started = now();
        List<DueMatch> due = dueMatches(started);
        if (due.isEmpty()) {
            return;
        }

        if (ai.dailyLimitReached()) {
            LOG.info("Pre-match refresh skipped: daily AI call limit reached (" + due.size() + " matches due).");
            due.forEach(this::unmark);

            return;
        }

        AtomicInteger generated = new AtomicInteger();
        List<String> failed = Collections.synchronizedList(new ArrayList<>());
        ExecutorService pool = Executors.newFixedThreadPool(Math.min(parallelism, due.size()));
        try {
            for (DueMatch item : due) {
                pool.execute(() -> refresh(item, generated, failed));
            }
        } finally {
            pool.shutdown();
            awaitEnd(pool);
        }

        runs.add(JobAdmin.PRE_MATCH, new JobRun(started, now(), true, null, due.size(), generated.get(), 0, List.copyOf(failed), List.of()));
        LOG.info("Pre-match refresh: " + due.size() + " matches, " + generated.get() + " regenerated, " + failed.size() + " failed.");
    }

    private void refresh(DueMatch item, AtomicInteger generated, List<String> failed) {
        MatchSummary match = item.match();
        ForecastResult forecast;
        try {
            forecast = forecasts.regenerate(match, ForecastService.PRE_MATCH);
            generated.incrementAndGet();
        } catch (RuntimeException ex) {
            unmark(item);
            failed.add(match.homeTeam() + " – " + match.awayTeam());
            LOG.warn("Pre-match refresh failed for fixture " + match.id() + ".", ex);

            return;
        }

        try {
            if (ForecastChange.changed(forecast)) {
                notifications.notifyForecastChanged(match.id(), language -> ForecastChange.message(match, forecast, language));
            }
        } catch (RuntimeException ex) {
            LOG.warn("Forecast change notification failed for fixture " + match.id() + ".", ex);
        }
    }

    // İşaret kaldırılınca sonraki tarama maçı yeniden dener.
    private void unmark(DueMatch item) {
        locks.release(V1Keys.PRE_MATCH_DONE + item.match().id(), item.lease());
    }

    // Kayıttaki saat eskimiş olabileceği için geniş aralık okunur; kesin karar maçın güncel bilgisiyle verilir.
    private List<DueMatch> dueMatches(OffsetDateTime now) {
        List<Integer> ids = jdbc.sql("SELECT fixture_id FROM matchforecast.forecasts WHERE kickoff >= :from AND kickoff <= :to ORDER BY kickoff")
            .param("from", now.minusHours(1)).param("to", now.plusMinutes(preMatchMinutes + 60L))
            .query(Integer.class).list();

        List<DueMatch> due = new ArrayList<>();
        for (Integer id : ids) {
            try {
                MatchSummary match = matches.getMatch(id).orElse(null);
                // Resmi 11 yoksa maç işaretlenmez, sonraki taramada yeniden bakılır.
                if (match == null || !isDue(match, now, preMatchMinutes) || lineupPages.complete(match, data.lineups(id)).size() < 2) {
                    continue;
                }

                DistributedLock.Lease lease = locks.acquire(V1Keys.PRE_MATCH_DONE + id, DONE_TTL, false);
                if (lease.acquired()) {
                    due.add(new DueMatch(match, lease));
                }
            } catch (RuntimeException ex) {
                LOG.warn("Pre-match refresh: fixture " + id + " could not be loaded; skipped.", ex);
            }
        }

        return due;
    }

    private static void awaitEnd(ExecutorService pool) {
        try {
            if (!pool.awaitTermination(RUNNING_TTL.toMinutes(), TimeUnit.MINUTES)) {
                pool.shutdownNow();
            }
        } catch (InterruptedException ex) {
            pool.shutdownNow();
            Thread.currentThread().interrupt();
        }
    }

    private OffsetDateTime now() {
        return OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
    }
}
