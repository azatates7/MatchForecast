package com.matchforecast.backendv2.models.common.message;

import java.time.OffsetDateTime;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

/**
 * Görüntüleme olayı (v1'deki ForecastView).
 *
 * @param fixtureId Maç numarası
 * @param kickoff Başlama zamanı
 */
@JsonIgnoreProperties(ignoreUnknown = true)
public record ForecastViewPayload(Integer fixtureId, OffsetDateTime kickoff) {
}
