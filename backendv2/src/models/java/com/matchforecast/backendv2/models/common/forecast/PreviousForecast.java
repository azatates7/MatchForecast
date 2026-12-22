package com.matchforecast.backendv2.models.common.forecast;

import java.time.OffsetDateTime;

/**
 * Maç öncesi yenilemeden (resmi 11'le) önceki tahminin özeti; ekrandaki "tahmin değişti / değişmedi" notu için.
 *
 * @param generatedAt Önceki tahminin üretildiği an
 * @param outcomes Önceki olasılıklar
 */
public record PreviousForecast(OffsetDateTime generatedAt, OutcomeProbabilities outcomes) {
}
