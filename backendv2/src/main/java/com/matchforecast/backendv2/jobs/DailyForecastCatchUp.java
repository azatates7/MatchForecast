package com.matchforecast.backendv2.jobs;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.LocalTime;
import java.time.OffsetDateTime;
import java.util.Date;
import java.util.List;

import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.response.admin.JobRun;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.quartz.DisallowConcurrentExecution;
import org.quartz.Job;
import org.quartz.JobBuilder;
import org.quartz.JobExecutionContext;
import org.quartz.Scheduler;
import org.quartz.SchedulerException;
import org.quartz.TriggerBuilder;
import org.springframework.boot.ApplicationArguments;
import org.springframework.boot.ApplicationRunner;
import org.springframework.boot.autoconfigure.condition.ConditionalOnProperty;
import org.springframework.stereotype.Component;

/**
 * Kaçan ya da yarım kalan gece analizini açılışta telafi eder (v1'deki DailyForecastCatchUpService).
 * Quartz bellekte çalıştığı için uygulama planlı saatte kapalıysa o çalışma hiç yapılmaz. Açılıştan 1 dakika sonra bir kez bakılır: bugünün geçmiş son planlı saatinden beri çalışma yoksa iş force=false ile bir kez çalışır (hazır maçlar atlanır).
 * Yarım kalan çalışma kaydedilmediği için (DailyForecastRunner) kaçmış sayılır.
 * Günün ilk planlı saatinden önce dünün son planlı saatine bakılır; yalnızca bugünün maçlarını hazırlayan çalışma (23:00 ve sonrası) telafi edilir.
 * V1'de bu ek kurala gerek yoktur: Hangfire yarım kalan işi veritabanında tutar.
 */
@Component
@ConditionalOnProperty(name = "matchforecast.jobs.enabled", havingValue = "true")
public class DailyForecastCatchUp implements ApplicationRunner {

    private static final Duration STARTUP_DELAY = Duration.ofMinutes(1);
    // Çalışma planlı saatten birkaç saniye sonra başlar; saat farkı için pay.
    private static final Duration TOLERANCE = Duration.ofMinutes(1);
    private static final Log LOG = LogFactory.getLog(DailyForecastCatchUp.class);

    private final Scheduler scheduler;
    private final Clock clock;

    /**
     * @param scheduler Quartz zamanlayıcısı
     * @param clock Saat
     */
    public DailyForecastCatchUp(Scheduler scheduler, Clock clock) {
        this.scheduler = scheduler;
        this.clock = clock;
    }

    /**
     * @param args Uygulama argümanları
     * @throws SchedulerException Quartz kaydı yapılamazsa
     */
    @Override
    public void run(ApplicationArguments args) throws SchedulerException {
        scheduler.scheduleJob(JobBuilder.newJob(CheckJob.class).withIdentity("daily-forecast-catch-up").build(),
            TriggerBuilder.newTrigger().withIdentity("daily-forecast-catch-up").startAt(Date.from(clock.instant().plus(STARTUP_DELAY))).build());
    }

    /**
     * @param times Planlı saatler (İstanbul)
     * @param now Şimdi
     * @param latestStart Son çalışmanın başlangıcı; yoksa null
     * @return Kaçan planlı çalışmanın zamanı; kaçan yoksa null
     */
    static OffsetDateTime missedRun(List<LocalTime> times, OffsetDateTime now, OffsetDateTime latestStart) {
        OffsetDateTime local = now.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime();
        LocalTime passed = times.stream().filter(time -> !time.isAfter(local.toLocalTime())).max(LocalTime::compareTo).orElse(null);
        LocalTime latest = passed != null ? passed : times.stream().max(LocalTime::compareTo).orElse(null);
        if (latest == null) {
            return null;
        }

        LocalDate day = passed != null ? local.toLocalDate() : local.toLocalDate().minusDays(1);
        OffsetDateTime scheduled = day.atTime(latest).atZone(MatchProvider.ISTANBUL).toOffsetDateTime();
        // Dünün akşam 23:00'ten önceki çalışması dünün maçları içindi.
        if (passed == null && !DailyForecastTargets.targetDay(scheduled).equals(local.toLocalDate())) {
            return null;
        }

        return latestStart != null && !latestStart.isBefore(scheduled.minus(TOLERANCE)) ? null : scheduled;
    }

    /**
     * Açılıştan sonraki tek kontrol.
     */
    @DisallowConcurrentExecution
    public static class CheckJob implements Job {

        private final JobAdmin admin;
        private final JobRunStore runs;
        private final DailyForecastRunner runner;
        private final Clock clock;

        /**
         * @param admin Planlı saatler
         * @param runs Çalışma kaydı
         * @param runner Gece analizi
         * @param clock Saat
         */
        public CheckJob(JobAdmin admin, JobRunStore runs, DailyForecastRunner runner, Clock clock) {
            this.admin = admin;
            this.runs = runs;
            this.runner = runner;
            this.clock = clock;
        }

        /**
         * @param context Quartz bağlamı
         */
        @Override
        public void execute(JobExecutionContext context) {
            try {
                // Süren çalışma (planlı ya da elle) telafi sayılır.
                if (runner.progress() != null) {
                    return;
                }

                List<JobRun> recent = runs.recent(JobRunStore.DAILY_FORECASTS, 1);
                OffsetDateTime latest = recent.isEmpty() ? null : recent.get(0).startedAt();
                OffsetDateTime missed = missedRun(admin.currentTimes(), OffsetDateTime.now(clock), latest);
                if (missed == null) {
                    return;
                }

                LOG.warn("Daily forecast run planned for " + missed + " was missed (last run: " + latest + "); running it now.");
                runner.run(false, null);
            } catch (RuntimeException ex) {
                LOG.error("Daily forecast catch-up failed.", ex);
            }
        }
    }
}
