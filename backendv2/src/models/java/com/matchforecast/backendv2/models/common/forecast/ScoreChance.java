package com.matchforecast.backendv2.models.common.forecast;

/**
 * @param home Ev sahibi golü
 * @param away Deplasman golü
 * @param percent Olasılık (%)
 */
public record ScoreChance(int home, int away, int percent) {
}
