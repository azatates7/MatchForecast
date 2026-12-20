package com.matchforecast.backendv2.jobs;

import org.quartz.DisallowConcurrentExecution;
import org.quartz.Job;
import org.quartz.JobExecutionContext;

/**
 * Gece analizinin Quartz işi; asıl iş DailyForecastRunner'da.
 * Quartz'ın otomatik tekrarı yok: başarısız maçlar tek tek loglanır, tüm işi baştan çalıştırmak AI maliyetini katlar (v1'de AutomaticRetry = 0).
 */
@DisallowConcurrentExecution
public class DailyForecastJob implements Job {

    private final DailyForecastRunner runner;

    /**
     * @param runner Gece analizi
     */
    public DailyForecastJob(DailyForecastRunner runner) {
        this.runner = runner;
    }

    /**
     * Zamanlanmış çalışma (force=false, başlatan yok).
     *
     * @param context Quartz bağlamı
     */
    @Override
    public void execute(JobExecutionContext context) {
        runner.run(false, null);
    }
}