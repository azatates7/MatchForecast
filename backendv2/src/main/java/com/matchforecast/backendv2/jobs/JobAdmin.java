package com.matchforecast.backendv2.jobs;

import java.time.Clock;
import java.time.Instant;
import java.time.LocalTime;
import java.time.OffsetDateTime;
import java.time.format.DateTimeFormatter;
import java.time.format.DateTimeParseException;
import java.time.format.ResolverStyle;
import java.util.ArrayList;
import java.util.List;
import java.util.Optional;
import java.util.TreeSet;

import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.matches.MatchProvider;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.quartz.Scheduler;
import org.quartz.SchedulerException;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.core.env.Environment;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * Yönetim paneli "Zamanlanmış işler" sekmesinin v2 tarafı; v1'deki JobsController'ın iş mantığı.
 * - Durum: çalışma saatleri, sonraki çalışma, saatleri en son değiştiren, süren çalışmanın ilerlemesi, son 3 çalışma (job_run_details; v1'in çalışmaları da görünür).
 * - Saat değişikliği Quartz'a hemen uygulanır ve app_settings'teki DailyForecast:Times'a yazılır (v1 ile ortak ayar; açılışta bu değer okunur).
 * - V2'nin işleri kapalıysa (JobsV2__Enabled=false) elle başlatma ve saat değişikliği reddedilir: v1'in işiyle aynı maçlar iki kez üretilmesin.
 */
@Service
public class JobAdmin {

    public static final int MAX_TIMES = 6;
    public static final String TIMES_SETTING_KEY = "DailyForecast:Times";
    public static final String PRE_MATCH = "pre-match";

    private static final Log LOG = LogFactory.getLog(JobAdmin.class);
    private static final String TARGET_PROJECT = "MatchForecast.Api";
    private static final DateTimeFormatter HOUR_MINUTE = DateTimeFormatter.ofPattern("HH:mm").withResolverStyle(ResolverStyle.STRICT);
    private static final int RECENT_RUN_COUNT = 3;
    private static final int RECENT_PRE_MATCH_COUNT = 5;

    /**
     * V1'deki DailyForecastJobStatusResponse; alan adları ve sırası aynı.
     *
     * @param enabled V2'nin işleri açık mı
     * @param times Çalışma saatleri (HH:mm)
     * @param cron Saat listesine çevrilemeyen eski cron (v2'de her zaman null)
     * @param timeZone Saat dilimi
     * @param nextRun Sonraki çalışma
     * @param scheduleUpdatedBy Saatleri en son değiştiren
     * @param scheduleUpdatedAt Saatlerin en son değiştiği an
     * @param running Süren çalışmanın ilerlemesi
     * @param recentRuns Son çalışmalar
     * @param preMatchEnabled Maç öncesi yenileme v2'de açık mı (JobsV2__PreMatch ve Forecast__PreMatchRefresh)
     * @param preMatchMinutes Maç öncesi yenilemenin kaç dakika kala yapıldığı
     * @param recentPreMatchRuns Maç öncesi yenilemenin son çalışmaları (v1 ve v2)
     */
    public record Status(boolean enabled, List<String> times, String cron, String timeZone, OffsetDateTime nextRun, String scheduleUpdatedBy,
                         OffsetDateTime scheduleUpdatedAt, DailyForecastRunner.Progress running, List<JobRunStore.Run> recentRuns,
                         boolean preMatchEnabled, int preMatchMinutes, List<JobRunStore.Run> recentPreMatchRuns) {
    }

    private record SettingRow(String updatedBy, OffsetDateTime updatedAt) {
    }

    private final boolean enabled;
    private final Scheduler scheduler;
    private final DailyForecastRunner runner;
    private final JobRunStore runs;
    private final JdbcClient jdbc;
    private final Clock clock;
    private final String environmentName;
    private final String times;
    private final String cron;
    private final int preMatchMinutes;
    private final boolean preMatchEnabled;

    /**
     * @param enabled V2'nin işleri açık mı (matchforecast.jobs.enabled)
     * @param scheduler Quartz zamanlayıcısı
     * @param runner Gece analizi
     * @param runs Çalışma kaydı
     * @param jdbc JDBC istemcisi (app_settings)
     * @param clock Saat
     * @param environment Spring ortamı (ASPNETCORE_ENVIRONMENT: hangi ortamın ayar satırı)
     * @param times Açılıştaki çalışma saatleri
     * @param cron Saatler boşsa günlük cron
     * @param preMatchMinutes Maç öncesi yenilemenin kaç dakika kala yapıldığı
     * @param preMatchRefresh V1'deki Forecast:PreMatchRefresh
     * @param jobs İş ayarları
     */
    public JobAdmin(@Value("${matchforecast.jobs.enabled:false}") boolean enabled, Scheduler scheduler, DailyForecastRunner runner, JobRunStore runs,
                    JdbcClient jdbc, Clock clock, Environment environment, @Value("${matchforecast.jobs.daily-forecast.times:}") String times,
                    @Value("${matchforecast.jobs.daily-forecast.cron:45 23 * * *}") String cron,
                    @Value("${matchforecast.forecast.pre-match-minutes:45}") int preMatchMinutes,
                    @Value("${matchforecast.forecast.pre-match-refresh:true}") boolean preMatchRefresh, JobsProperties jobs) {
        this.enabled = enabled;
        this.scheduler = scheduler;
        this.runner = runner;
        this.runs = runs;
        this.jdbc = jdbc;
        this.clock = clock;
        this.environmentName = environment.getProperty("ASPNETCORE_ENVIRONMENT", "Development");
        this.times = times;
        this.cron = cron;
        this.preMatchMinutes = preMatchMinutes;
        this.preMatchEnabled = preMatchRefresh && jobs.preMatch();
    }

    /**
     * @return V2'nin işleri açık mı
     */
    public boolean isEnabled() {
        return enabled;
    }

    /**
     * @return Sekmedeki durum
     */
    public Status status() {
        List<LocalTime> scheduled = currentTimes();
        OffsetDateTime nextRun = null;
        if (enabled) {
            try {
                Instant next = JobSchedules.nextRun(scheduler);
                nextRun = next == null ? null : next.atZone(MatchProvider.ISTANBUL).toOffsetDateTime();
            } catch (SchedulerException ex) {
                LOG.warn("Next daily forecast run could not be read.", ex);
            }
        }

        Optional<SettingRow> setting = timesSetting();

        return new Status(enabled, scheduled.stream().map(HOUR_MINUTE::format).toList(), null, "Europe/Istanbul", nextRun,
            setting.map(SettingRow::updatedBy).orElse(null), setting.map(SettingRow::updatedAt).orElse(null), runner.progress(),
            runs.recent(JobRunStore.DAILY_FORECASTS, RECENT_RUN_COUNT), preMatchEnabled, preMatchMinutes, runs.recent(PRE_MATCH, RECENT_PRE_MATCH_COUNT));
    }

    /**
     * Saatleri değiştirir: Quartz'a hemen uygulanır ve app_settings'e yazılır.
     *
     * @param newTimes Doğrulanmış saatler
     * @param updatedBy Değiştiren kullanıcı adı
     * @throws SchedulerException Quartz kaydı yapılamazsa
     */
    public void updateSchedule(List<LocalTime> newTimes, String updatedBy) throws SchedulerException {
        JobSchedules.schedule(scheduler, newTimes);
        OffsetDateTime now = OffsetDateTime.now(clock);
        // Silinmiş satır varsa yeniden kullanılır (benzersiz indeks: ortam + proje + anahtar).
        jdbc.sql("""
                INSERT INTO matchforecast.app_settings (key, value, description, target_project, environment, is_encrypted, is_deleted, status, created_at, created_by)
                VALUES (:key, :value, :description, :targetProject, :environment, FALSE, FALSE, 0, :now, :by)
                ON CONFLICT (environment, target_project, key) DO UPDATE SET value = EXCLUDED.value, is_encrypted = FALSE, is_deleted = FALSE,
                    updated_at = :now, updated_by = :by
                """)
            .param("key", TIMES_SETTING_KEY).param("value", format(newTimes))
            .param("description", "Gece maç analizinin her gün çalışma saatleri (admin paneli => Zamanlanmış işler).")
            .param("targetProject", TARGET_PROJECT).param("environment", environmentName)
            .param("now", now).param("by", updatedBy == null || updatedBy.isBlank() ? "System" : updatedBy)
            .update();
        LOG.info("Daily forecast schedule changed to " + format(newTimes) + " by " + updatedBy + ".");
    }

    /**
     * İstekteki saatleri doğrular; v1'deki kural: 1-6 saat, SS:dd ya da S:dd.
     *
     * @param raw İstekteki saatler
     * @return Sıralı, tekrarsız saatler; geçersizse null
     */
    public static List<LocalTime> parseTimes(List<String> raw) {
        if (raw == null || raw.isEmpty() || raw.size() > MAX_TIMES) {
            return null;
        }

        TreeSet<LocalTime> parsed = new TreeSet<>();
        for (String value : raw) {
            LocalTime time = parseTime(value);
            if (time == null) {
                return null;
            }

            parsed.add(time);
        }

        return new ArrayList<>(parsed);
    }

    /**
     * @param newTimes Saatler
     * @return "00:15,12:15"
     */
    static String format(List<LocalTime> newTimes) {
        return String.join(",", newTimes.stream().sorted().map(HOUR_MINUTE::format).toList());
    }

    private static LocalTime parseTime(String value) {
        if (value == null) {
            return null;
        }

        String trimmed = value.trim();
        if (!trimmed.matches("\\d{1,2}:\\d{2}")) {
            return null;
        }

        try {
            return LocalTime.parse(trimmed.length() == 4 ? "0" + trimmed : trimmed, HOUR_MINUTE);
        } catch (DateTimeParseException ex) {
            return null;
        }
    }

    /**
     * Kayıtlı tetikleyicilerin saatleri yerine ayar okunur: saat değişikliği Quartz'a ve ayara birlikte yazıldığı için ikisi aynıdır; ayar satırı yoksa açılıştaki değer.
     *
     * @return Saatler
     */
    List<LocalTime> currentTimes() {
        try {
            Optional<String> stored = jdbc.sql("""
                    SELECT value FROM matchforecast.app_settings
                    WHERE environment = :environment AND target_project = :targetProject AND key = :key AND NOT is_deleted AND NOT is_encrypted
                    """)
                .param("environment", environmentName).param("targetProject", TARGET_PROJECT).param("key", TIMES_SETTING_KEY)
                .query(String.class).optional();
            if (stored.isPresent()) {
                return JobSchedules.resolve(stored.get(), cron);
            }
        } catch (RuntimeException ex) {
            LOG.warn("Daily forecast times setting could not be read.", ex);
        }

        return JobSchedules.resolve(times, cron);
    }

    private Optional<SettingRow> timesSetting() {
        try {
            return jdbc.sql("""
                    SELECT COALESCE(updated_by, created_by) AS changed_by, COALESCE(updated_at, created_at) AS changed_at FROM matchforecast.app_settings
                    WHERE environment = :environment AND target_project = :targetProject AND key = :key AND NOT is_deleted
                    """)
                .param("environment", environmentName).param("targetProject", TARGET_PROJECT).param("key", TIMES_SETTING_KEY)
                .query((rs, row) -> new SettingRow(rs.getString("changed_by"),
                    Optional.ofNullable(rs.getObject("changed_at", OffsetDateTime.class)).map(at -> at.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime()).orElse(null)))
                .optional();
        } catch (RuntimeException ex) {
            LOG.warn("Daily forecast times setting could not be read.", ex);

            return Optional.empty();
        }
    }
}