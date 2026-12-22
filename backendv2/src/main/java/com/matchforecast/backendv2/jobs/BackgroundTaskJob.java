package com.matchforecast.backendv2.jobs;

import java.util.List;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.quartz.DisallowConcurrentExecution;
import org.quartz.Job;
import org.quartz.JobExecutionContext;

/**
 * Arka plan işlerinin ortak Quartz işi; hangi işin çalışacağı iş verisindeki addan bulunur.
 * Önceki tur bitmeden aynı iş yeniden başlamaz (kural Quartz anahtarına göredir, farklı işler birbirini beklemez).
 */
@DisallowConcurrentExecution
public class BackgroundTaskJob implements Job {

    static final String TASK = "task";

    private static final Log LOG = LogFactory.getLog(BackgroundTaskJob.class);

    private final List<BackgroundTask> tasks;

    /**
     * @param tasks Bütün arka plan işleri
     */
    public BackgroundTaskJob(List<BackgroundTask> tasks) {
        this.tasks = tasks;
    }

    /**
     * @param context Quartz bağlamı
     */
    @Override
    public void execute(JobExecutionContext context) {
        String name = context.getMergedJobDataMap().getString(TASK);
        for (BackgroundTask task : tasks) {
            if (!task.name().equals(name)) {
                continue;
            }

            try {
                task.runOnce();
            } catch (RuntimeException ex) {
                LOG.warn("Background task " + name + " failed; it will be tried again on the next run.", ex);
            }
        }
    }
}
