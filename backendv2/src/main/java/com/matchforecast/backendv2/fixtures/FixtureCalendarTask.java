package com.matchforecast.backendv2.fixtures;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;

import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.config.FixtureCalendarProperties;
import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.jobs.BackgroundTask;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.FixtureCalendar;
import org.springframework.stereotype.Component;

/**
 * Fikstürü haftada bir, gece yeniler; v1'deki FixtureCalendarWorker ile aynı kurallar.
 * Saatte bir bakılır: dosya yoksa hemen, eksik günü varsa ertesi gece, yoksa FixtureCalendar__RefreshDays dolunca 03:00-06:00 arasında yenilenir. Gece kaçırılırsa bir gün sonra saat beklenmez.
 * Açık olması için JobsV2__FixtureCalendar, FixtureCalendar__Enabled ve API-Football anahtarı gerekir.
 */
@Component
public class FixtureCalendarTask implements BackgroundTask {

    private static final Duration RETRY_INTERVAL = Duration.ofHours(20);
    private static final int NIGHT_START = 3;
    private static final int NIGHT_END = 6;

    private final FixtureCalendarStore store;
    private final FixtureCalendarUpdater updater;
    private final int refreshDays;
    private final boolean enabled;
    private final Clock clock;
    private volatile OffsetDateTime lastAttempt;

    /**
     * @param store Fikstür dosyası
     * @param updater Fikstürü yenileyen servis
     * @param properties Fikstür ayarları
     * @param jobs İş ayarları
     * @param apiFootball API-Football ayarları (anahtar var mı)
     * @param clock Saat
     */
    public FixtureCalendarTask(FixtureCalendarStore store, FixtureCalendarUpdater updater, FixtureCalendarProperties properties,
                               JobsProperties jobs, ApiFootballProperties apiFootball, Clock clock) {
        this.store = store;
        this.updater = updater;
        this.refreshDays = properties.refreshDays();
        this.enabled = jobs.fixtureCalendar() && properties.enabled() && apiFootball.apiKey() != null && !apiFootball.apiKey().isBlank();
        this.clock = clock;
    }

    @Override
    public String name() {
        return "fixture-calendar";
    }

    @Override
    public boolean enabled() {
        return enabled;
    }

    @Override
    public Duration startDelay() {
        return Duration.ofMinutes(2);
    }

    @Override
    public Duration interval() {
        return Duration.ofHours(1);
    }

    @Override
    public void runOnce() {
        OffsetDateTime now = OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
        if (!isDue(store.read().orElse(null), now, refreshDays, lastAttempt)) {
            return;
        }

        lastAttempt = now;
        updater.update();
    }

    /**
     * Fikstür şimdi yenilenmeli mi.
     *
     * @param calendar Kayıtlı fikstür; yoksa null
     * @param now Şu an, İstanbul saatiyle
     * @param refreshDays Yenileme aralığı (gün)
     * @param lastAttempt Bu çalışmadaki son deneme; yoksa null
     * @return Yenilenecekse true
     */
    static boolean isDue(FixtureCalendar calendar, OffsetDateTime now, int refreshDays, OffsetDateTime lastAttempt) {
        if (lastAttempt != null && Duration.between(lastAttempt, now).compareTo(RETRY_INTERVAL) < 0) {
            return false;
        }

        if (calendar == null) {
            return true;
        }

        Duration age = Duration.between(calendar.updatedAt(), now);
        Duration limit = calendar.missingDays().isEmpty() ? Duration.ofDays(Math.max(1, refreshDays)).minusHours(4) : RETRY_INTERVAL;
        boolean night = now.getHour() >= NIGHT_START && now.getHour() < NIGHT_END;

        return age.compareTo(limit) >= 0 && (night || age.compareTo(limit.plusDays(1)) >= 0);
    }
}
