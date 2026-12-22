package com.matchforecast.backendv2.models.common.match;

/**
 * Takımın maç istatistikleri; v1'deki TeamMatchStats.
 *
 * @param shots Toplam şut
 * @param shotsOnTarget İsabetli şut
 * @param possession Topa sahip olma (%)
 * @param corners Korner
 * @param yellowCards Sarı kart
 * @param redCards Kırmızı kart
 * @param fouls Faul
 * @param expectedGoals xG
 */
public record TeamMatchStats(Integer shots, Integer shotsOnTarget, Integer possession, Integer corners, Integer yellowCards, Integer redCards,
                             Integer fouls, Double expectedGoals) {
}
