package com.matchforecast.backendv2.models.response.match;

/**
 * @param outcome En olası sonuç (home / draw / away)
 * @param probability Olasılığı (%)
 * @param hit Tuttu mu; skor yoksa null
 * @param score Beklenen skor ("2-1")
 */
public record SettledOutcome(String outcome, int probability, Boolean hit, String score) {
}
