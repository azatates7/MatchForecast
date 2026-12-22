package com.matchforecast.backendv2.models.common.message;

import java.time.OffsetDateTime;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

/**
 * Tahmin gövdesinden kayıt için gereken alanlar.
 *
 * @param match Maç bilgisi
 * @param generatedAt Tahminin üretildiği an
 */
@JsonIgnoreProperties(ignoreUnknown = true)
public record ForecastPayload(ForecastMatchInfo match, OffsetDateTime generatedAt) {
}
