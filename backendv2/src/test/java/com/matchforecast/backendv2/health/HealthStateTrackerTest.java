package com.matchforecast.backendv2.health;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.Map;

import com.matchforecast.backendv2.health.HealthStateTracker.Change;
import com.matchforecast.backendv2.health.HealthStateTracker.Check;
import com.matchforecast.backendv2.health.HealthStateTracker.Status;
import org.junit.jupiter.api.Test;

/**
 * Sağlık izleme: değişiklik ancak ardışık kontrollerde aynı kalınca bildirilir (v1'deki HealthMonitorTests örnekleri).
 */
class HealthStateTrackerTest {

    private static Map<String, Check> state(Status redis) {
        return Map.of("database", new Check(Status.Healthy, null), "redis", new Check(redis, "Redis'e ulaşılamıyor"));
    }

    @Test
    void reportsChangeOnceAfterConsecutiveChecks() {
        HealthStateTracker tracker = new HealthStateTracker(2);

        assertThat(tracker.update(state(Status.Degraded))).isEmpty();
        assertThat(tracker.update(state(Status.Degraded))).containsExactly(new Change("redis", Status.Healthy, Status.Degraded, "Redis'e ulaşılamıyor"));
        assertThat(tracker.update(state(Status.Degraded))).isEmpty();
    }

    @Test
    void ignoresShortFlaps() {
        HealthStateTracker tracker = new HealthStateTracker(2);

        assertThat(tracker.update(state(Status.Degraded))).isEmpty();
        assertThat(tracker.update(state(Status.Healthy))).isEmpty();
        assertThat(tracker.update(state(Status.Degraded))).isEmpty();
    }

    @Test
    void subjectsDescribeProblemAndRecovery() {
        assertThat(HealthMonitorTask.subject(new Change("redis", Status.Degraded, Status.Healthy, null), "Production"))
            .isEqualTo("[MatchForecast][Production] Düzeldi: Redis");
        assertThat(HealthMonitorTask.subject(new Change("database", Status.Healthy, Status.Unhealthy, null), "Production"))
            .isEqualTo("[MatchForecast][Production] Sorun: Veritabanı çalışmıyor");
        assertThat(HealthMonitorTask.subject(new Change("redis", Status.Healthy, Status.Degraded, null), "Production"))
            .isEqualTo("[MatchForecast][Production] Sorun: Redis kısmen çalışıyor");
    }
}
