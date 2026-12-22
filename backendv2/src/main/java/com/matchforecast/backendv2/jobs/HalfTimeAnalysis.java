package com.matchforecast.backendv2.jobs;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.forecasts.ForecastViewer;
import com.matchforecast.backendv2.locks.DistributedLock;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import jakarta.annotation.PreDestroy;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * Devre arasındaki maçların ikinci yarı analizini üretir; v1'deki HalfTimeAnalysisJob ile aynı kurallar.
 * Zamanlanmaz, yalnızca yönetim panelinden başlatılır ve tek tarama yapar.
 * Kapsam: tahmini kayıtlı ve şu an devre arasında olan maçlar; saat 03:00'e kadar önceki günün listesine de bakılır.
 * Her maç bir kez denenir (6 saatlik işaret; v1 ile ortak anahtar).
 */
@Service
public class HalfTimeAnalysis {

    static final String INITIATOR = "half-time";

    private static final String RUNNING_KEY = "jobs:half-time:running";
    private static final String DONE_KEY = "jobs:half-time:done:";
    private static final Duration RUNNING_TTL = Duration.ofMinutes(10);
    private static final Duration DONE_TTL = Duration.ofHours(6);
    private static final Log LOG = LogFactory.getLog(HalfTimeAnalysis.class);

    private final JdbcClient jdbc;
    private final MatchProvider matches;
    private final ForecastService forecasts;
    private final ForecastViewer viewer;
    private final DistributedLock locks;
    private final Clock clock;
    private final boolean enabled;
    private final ExecutorService background = Executors.newSingleThreadExecutor(runnable -> {
        Thread thread = new Thread(runnable, "half-time-analysis");
        thread.setDaemon(true);

        return thread;
    });

    /**
     * @param jdbc JDBC istemcisi
     * @param matches Maç sağlayıcı
     * @param forecasts Tahmin üretimi
     * @param viewer İkinci yarı analizinin ayarı
     * @param locks Örnekler arası kilit
     * @param clock Saat
     * @param jobs İş ayarları
     */
    public HalfTimeAnalysis(JdbcClient jdbc, MatchProvider matches, ForecastService forecasts, ForecastViewer viewer, DistributedLock locks,
                            Clock clock, JobsProperties jobs) {
        this.jdbc = jdbc;
        this.matches = matches;
        this.forecasts = forecasts;
        this.viewer = viewer;
        this.locks = locks;
        this.clock = clock;
        this.enabled = jobs.halfTime();
    }

    /**
     * @return İş v2'de açık mı (JobsV2__HalfTime)
     */
    public boolean isEnabled() {
        return enabled;
    }

    /**
     * @return İkinci yarı analizi açık mı (Forecast__SecondHalf)
     */
    public boolean secondHalfEnabled() {
        return viewer.secondHalfEnabled();
    }

    /**
     * @return İş v1'de ya da v2'de çalışıyor mu
     */
    public boolean isRunning() {
        return locks.isHeld(RUNNING_KEY);
    }

    /**
     * İşi arka planda başlatır.
     */
    public void startInBackground() {
        background.execute(() -> {
            try {
                run();
            } catch (RuntimeException ex) {
                LOG.warn("Half-time analysis failed.", ex);
            }
        });
    }

    /**
     * Tek tarama yapar.
     */
    void run() {
        DistributedLock.Lease lease = locks.acquire(RUNNING_KEY, RUNNING_TTL, false);
        if (!lease.acquired()) {
            return;
        }

        try {
            for (Integer id : halfTimeMatches()) {
                if (!locks.acquire(DONE_KEY + id, DONE_TTL, false).acquired()) {
                    continue;
                }

                try {
                    forecasts.secondHalf(id, INITIATOR);
                    LOG.info("Second-half analysis produced for fixture " + id + ".");
                } catch (RuntimeException ex) {
                    LOG.warn("Second-half analysis failed for fixture " + id + ".", ex);
                }
            }
        } finally {
            locks.release(RUNNING_KEY, lease);
        }
    }

    private List<Integer> halfTimeMatches() {
        OffsetDateTime now = OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
        List<MatchSummary> listed = new ArrayList<>(matches.getMatches(now.toLocalDate()));
        if (now.getHour() < 3) {
            listed.addAll(matches.getMatches(now.toLocalDate().minusDays(1)));
        }

        List<Integer> halfTime = listed.stream().filter(match -> "HT".equalsIgnoreCase(match.status())).map(MatchSummary::id).distinct().toList();
        if (halfTime.isEmpty()) {
            return List.of();
        }

        return jdbc.sql("SELECT fixture_id FROM matchforecast.forecasts WHERE fixture_id IN (:ids)").param("ids", halfTime).query(Integer.class).list();
    }

    @PreDestroy
    void shutdown() {
        background.shutdown();
    }
}
