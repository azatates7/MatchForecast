package com.matchforecast.backendv2.jobs;

import java.time.Clock;
import java.util.Date;
import java.util.List;
import java.util.Set;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.quartz.JobBuilder;
import org.quartz.JobDetail;
import org.quartz.Scheduler;
import org.quartz.SchedulerException;
import org.quartz.SimpleScheduleBuilder;
import org.quartz.Trigger;
import org.quartz.TriggerBuilder;
import org.springframework.boot.ApplicationArguments;
import org.springframework.boot.ApplicationRunner;
import org.springframework.stereotype.Component;

/**
 * Açık arka plan işlerini (BackgroundTask) açılışta Quartz'a kaydeder; ayarı kapalı olan iş hiç kaydedilmez.
 */
@Component
public class BackgroundTaskSchedules implements ApplicationRunner {

    private static final Log LOG = LogFactory.getLog(BackgroundTaskSchedules.class);

    private final Scheduler scheduler;
    private final List<BackgroundTask> tasks;
    private final Clock clock;

    /**
     * @param scheduler Quartz zamanlayıcısı
     * @param tasks Bütün arka plan işleri
     * @param clock Saat
     */
    public BackgroundTaskSchedules(Scheduler scheduler, List<BackgroundTask> tasks, Clock clock) {
        this.scheduler = scheduler;
        this.tasks = tasks;
        this.clock = clock;
    }

    /**
     * @param args Uygulama argümanları
     * @throws SchedulerException Quartz kaydı yapılamazsa
     */
    @Override
    public void run(ApplicationArguments args) throws SchedulerException {
        for (BackgroundTask task : tasks) {
            if (!task.enabled()) {
                continue;
            }

            JobDetail job = JobBuilder.newJob(BackgroundTaskJob.class)
                .withIdentity(task.name())
                .usingJobData(BackgroundTaskJob.TASK, task.name())
                .build();
            // Uzun süren turda kaçan tetiklemeler biriktirilmez, bir sonraki zamanda devam edilir.
            Trigger trigger = TriggerBuilder.newTrigger()
                .withIdentity(task.name())
                .startAt(Date.from(clock.instant().plus(task.startDelay())))
                .withSchedule(SimpleScheduleBuilder.simpleSchedule()
                    .withIntervalInMilliseconds(task.interval().toMillis())
                    .repeatForever()
                    .withMisfireHandlingInstructionNextWithRemainingCount())
                .build();
            scheduler.scheduleJob(job, Set.of(trigger), true);
            LOG.info("Background task " + task.name() + " scheduled every " + task.interval() + ".");
        }
    }
}
