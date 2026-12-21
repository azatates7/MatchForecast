package com.matchforecast.backendv2.jobs;

import java.time.Instant;
import java.time.LocalTime;
import java.time.format.DateTimeFormatter;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;
import java.util.TimeZone;
import java.util.TreeSet;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.quartz.CronScheduleBuilder;
import org.quartz.JobBuilder;
import org.quartz.JobDetail;
import org.quartz.Scheduler;
import org.quartz.SchedulerException;
import org.quartz.JobKey;
import org.quartz.Trigger;
import org.quartz.TriggerBuilder;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.boot.ApplicationArguments;
import org.springframework.boot.ApplicationRunner;
import org.springframework.boot.autoconfigure.condition.ConditionalOnProperty;
import org.springframework.stereotype.Component;

/**
 * Zamanlanmış işlerin kaydı; yalnızca matchforecast.jobs.enabled (JobsV2__Enabled) açıksa çalışır.
 * DİKKAT: v1'in gece işi çalışırken açılmamalı; iki sürüm aynı maçları ayrı ayrı üretir ve AI maliyeti iki katına çıkar. V1'den v2'ye geçişte (PR17) v1'in işi kapatılıp bu açılır.
 * Saatler v1'le aynı ayardan okunur (İstanbul saati): DailyForecast__Times ("00:15,12:15") doluysa o, değilse DailyForecast__Cron günlük tek saatse ("45 23 * * *") o; ikisi de okunamazsa 23:45.
 * Quartz bellekte çalışır (tek örnek): uygulama kapalıyken kaçan çalışma açılışta tekrarlanmaz, kaçarsa admin panelinden elle başlatılır.
 */
@Component
@ConditionalOnProperty(name = "matchforecast.jobs.enabled", havingValue = "true")
public class JobSchedules implements ApplicationRunner {

    static final LocalTime DEFAULT_TIME = LocalTime.of(23, 45);
    static final String JOB_KEY = "daily-forecasts";

    private static final Log LOG = LogFactory.getLog(JobSchedules.class);
    private static final TimeZone ISTANBUL = TimeZone.getTimeZone("Europe/Istanbul");
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("H:mm");

    private final Scheduler scheduler;
    private final String times;
    private final String cron;

    /**
     * @param scheduler Quartz zamanlayıcısı
     * @param times Çalışma saatleri ("00:15,12:15")
     * @param cron Saatler boşsa günlük cron ("45 23 * * *")
     */
    public JobSchedules(Scheduler scheduler, @Value("${matchforecast.jobs.daily-forecast.times:}") String times,
                        @Value("${matchforecast.jobs.daily-forecast.cron:45 23 * * *}") String cron) {
        this.scheduler = scheduler;
        this.times = times;
        this.cron = cron;
    }

    /**
     * Açılışta gece analizini saatleriyle kaydeder (önceki kayıt varsa değiştirilir).
     *
     * @param args Uygulama argümanları
     * @throws SchedulerException Quartz kaydı yapılamazsa
     */
    @Override
    public void run(ApplicationArguments args) throws SchedulerException {
        schedule(scheduler, resolve(times, cron));
    }

    /**
     * Gece analizini verilen saatlerle kaydeder; önceki tetikleyiciler kaldırılır (admin panelinden saat değişince de çağrılır, yeniden başlatma gerekmez).
     *
     * @param scheduler Quartz zamanlayıcısı
     * @param times Saatler (İstanbul)
     * @throws SchedulerException Quartz kaydı yapılamazsa
     */
    public static void schedule(Scheduler scheduler, List<LocalTime> times) throws SchedulerException {
        JobDetail job = JobBuilder.newJob(DailyForecastJob.class).withIdentity(JOB_KEY).storeDurably().build();
        Set<Trigger> triggers = new LinkedHashSet<>();
        for (LocalTime time : times) {
            triggers.add(TriggerBuilder.newTrigger()
                .withIdentity("daily-forecasts-" + time.format(DateTimeFormatter.ofPattern("HHmm")))
                .forJob(job)
                .withSchedule(CronScheduleBuilder.dailyAtHourAndMinute(time.getHour(), time.getMinute())
                    .inTimeZone(ISTANBUL)
                    .withMisfireHandlingInstructionDoNothing())
                .build());
        }

        // replace=true işi ve tetikleyicilerini değiştirir; eski saatlerin tetikleyicileri iş silinip yeniden eklenerek kaldırılır.
        if (scheduler.checkExists(JobKey.jobKey(JOB_KEY))) {
            scheduler.deleteJob(JobKey.jobKey(JOB_KEY));
        }

        scheduler.scheduleJob(job, triggers, true);
        LOG.info("Daily forecast job scheduled at " + times + " (Europe/Istanbul).");
    }

    /**
     * @param scheduler Quartz zamanlayıcısı
     * @return Gece analizinin sonraki çalışması; kayıtlı değilse null
     * @throws SchedulerException Quartz okunamazsa
     */
    public static Instant nextRun(Scheduler scheduler) throws SchedulerException {
        Instant next = null;
        for (Trigger trigger : scheduler.getTriggersOfJob(JobKey.jobKey(JOB_KEY))) {
            if (trigger.getNextFireTime() != null && (next == null || trigger.getNextFireTime().toInstant().isBefore(next))) {
                next = trigger.getNextFireTime().toInstant();
            }
        }

        return next;
    }

    /**
     * Çalışma saatleri; v1'deki DailyForecastSchedule.Resolve ile aynı kural.
     *
     * @param times Saat listesi ("00:15, 12:15"); geçersiz parçalar atlanır
     * @param cron Günlük cron ("dakika saat * * *")
     * @return Sıralı, tekrarsız saatler (en az bir saat)
     */
    static List<LocalTime> resolve(String times, String cron) {
        Set<LocalTime> parsed = new TreeSet<>();
        for (String part : (times == null ? "" : times).split(",")) {
            try {
                if (!part.isBlank()) {
                    parsed.add(LocalTime.parse(part.strip(), TIME));
                }
            } catch (DateTimeParseException ex) {
                LOG.warn("Invalid daily forecast time skipped: " + part);
            }
        }

        if (!parsed.isEmpty()) {
            return new ArrayList<>(parsed);
        }

        LocalTime fromCron = timeOf(cron);

        return List.of(fromCron != null ? fromCron : DEFAULT_TIME);
    }

    // "dakika saat * * *" biçimindeki cron'un saati; başka biçimdeyse null.
    private static LocalTime timeOf(String cron) {
        String[] parts = cron == null ? new String[0] : cron.trim().split("\\s+");
        if (parts.length != 5 || !"*".equals(parts[2]) || !"*".equals(parts[3]) || !"*".equals(parts[4])) {
            return null;
        }

        try {
            int minute = Integer.parseInt(parts[0]);
            int hour = Integer.parseInt(parts[1]);

            return minute >= 0 && minute < 60 && hour >= 0 && hour < 24 ? LocalTime.of(hour, minute) : null;
        } catch (NumberFormatException ex) {
            return null;
        }
    }
}