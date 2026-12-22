package com.matchforecast.backendv2.jobs;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;

import com.matchforecast.backendv2.config.JobsProperties;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * Günlük temizlik; v1'deki TokenCleanUpWorker ve ForecastRequestRetentionWorker birlikte.
 * - Refresh token: yalnızca süresi dolanlar. İptal edilmiş ama süresi dolmamış kayıt bilerek tutulur (çalınma tespiti ona dayanır).
 * - Şifre sıfırlama: kullanılmış ya da süresi dolmuş olanlar.
 * - Süresi dolan bekleyen kayıtlar, yedek kilitler ve SMS kodları.
 * - Tahmin işlem kaydı (forecast_requests): ForecastRequests__RetentionDays (30) günden eski satırlar.
 * Bir tablonun hatası diğerlerini durdurmaz.
 */
@Component
public class CleanupTask implements BackgroundTask {

    private static final Log LOG = LogFactory.getLog(CleanupTask.class);

    private final JdbcClient jdbc;
    private final Clock clock;
    private final boolean enabled;
    private final int retentionDays;

    /**
     * @param jdbc JDBC istemcisi
     * @param clock Saat
     * @param jobs İş ayarları
     * @param retentionDays Tahmin işlem kaydının saklanma süresi (gün, en az 1)
     */
    public CleanupTask(JdbcClient jdbc, Clock clock, JobsProperties jobs, @Value("${ForecastRequests__RetentionDays:30}") int retentionDays) {
        this.jdbc = jdbc;
        this.clock = clock;
        this.enabled = jobs.cleanup();
        this.retentionDays = Math.max(1, retentionDays);
    }

    @Override
    public String name() {
        return "cleanup";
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
        return Duration.ofDays(1);
    }

    @Override
    public void runOnce() {
        OffsetDateTime now = OffsetDateTime.now(clock);
        delete("refresh tokens", "DELETE FROM matchforecast.refresh_tokens WHERE expires_at <= :before", now);
        delete("password reset tokens", "DELETE FROM matchforecast.password_reset_tokens WHERE used_at IS NOT NULL OR expires_at <= :before", now);
        delete("pending registrations", "DELETE FROM matchforecast.pending_registrations WHERE expires_at <= :before", now);
        delete("locks", "DELETE FROM matchforecast.distributed_locks WHERE expires_at <= :before", now);
        delete("phone codes", "DELETE FROM matchforecast.phone_verifications WHERE expires_at <= :before", now);
        delete("forecast requests", "DELETE FROM matchforecast.forecast_requests WHERE requested_at < :before", now.minusDays(retentionDays));
    }

    private void delete(String what, String sql, OffsetDateTime before) {
        try {
            int rows = jdbc.sql(sql).param("before", before).update();
            LOG.info("Cleanup: " + rows + " " + what + " deleted.");
        } catch (RuntimeException ex) {
            LOG.warn("Cleanup of " + what + " failed; it will be tried again tomorrow.", ex);
        }
    }
}
