package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;
import java.util.List;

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
public record JobStatusResponse(boolean enabled, List<String> times, String cron, String timeZone, OffsetDateTime nextRun, String scheduleUpdatedBy,
                                OffsetDateTime scheduleUpdatedAt, JobProgress running, List<JobRun> recentRuns, boolean preMatchEnabled,
                                int preMatchMinutes, List<JobRun> recentPreMatchRuns) {
}
