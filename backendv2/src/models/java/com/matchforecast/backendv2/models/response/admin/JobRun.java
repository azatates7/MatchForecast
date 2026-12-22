package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;
import java.util.List;

/**
 * Çalışma özeti; v1'deki DailyForecastRunResponse.
 *
 * @param startedAt Başlangıç
 * @param finishedAt Bitiş
 * @param force Elle yeniden üretim mi
 * @param triggeredBy Elle başlatan; zamanlanmış çalışmada null
 * @param total Hedef maç sayısı
 * @param generated Üretilen
 * @param alreadyCached Zaten hazır olan
 * @param failed Başarısız maçlar ("Ev – Deplasman")
 * @param fixtureIds Hazırlanan maçlar
 */
public record JobRun(OffsetDateTime startedAt, OffsetDateTime finishedAt, boolean force, String triggeredBy, int total, int generated,
                     int alreadyCached, List<String> failed, List<Integer> fixtureIds) {
}
