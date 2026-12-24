package com.matchforecast.backendv2.models.common.match;

/**
 * Bet365'in maç öncesi oranları, olduğu gibi (marj çıkarılmaz); v1'deki Bet365Odds.
 * Yalnızca Admin görür; tahmin yanıtına ve "Bana Sor" verisine girmez.
 *
 * @param home Ev sahibi kazanır; oran yoksa null (diğerlerinde de)
 * @param draw Beraberlik
 * @param away Deplasman kazanır
 * @param over25 2,5 gol üstü
 * @param under25 2,5 gol altı
 * @param bttsYes Karşılıklı gol var
 * @param bttsNo Karşılıklı gol yok
 * @param firstHalfHome İlk yarı ev sahibi
 * @param firstHalfDraw İlk yarı beraberlik
 * @param firstHalfAway İlk yarı deplasman
 * @param updatedAt Oranların API-Football'daki güncellenme zamanı (ISO 8601); bilinmiyorsa null
 */
public record Bet365Odds(Double home, Double draw, Double away, Double over25, Double under25, Double bttsYes, Double bttsNo,
                         Double firstHalfHome, Double firstHalfDraw, Double firstHalfAway, String updatedAt) {
}
