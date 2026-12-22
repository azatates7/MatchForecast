package com.matchforecast.backendv2.models.response.accuracy;

import java.time.OffsetDateTime;

/**
 * @param fixtureId Maç numarası
 * @param kickoff Başlama zamanı (İstanbul)
 * @param league Lig
 * @param homeTeam Ev sahibi
 * @param awayTeam Deplasman
 * @param score Maç skoru ("2-1")
 * @param halfTimeScore İlk yarı skoru; yoksa null
 * @param predictedResult En olası sonuç (Home / Draw / Away)
 * @param predictedProbability Olasılığı
 * @param resultHit Tuttu mu
 * @param picks Seçilmiş tahmin
 * @param pickHits Tutan
 * @param hadAbsences Eksik oyuncu raporuyla üretilmiş mi
 * @param topPick Öne çıkan (ilk sıradaki) tahmin ve sonucu; sonucu belirlenemiyorsa null
 */
public record AccuracyMatch(int fixtureId, OffsetDateTime kickoff, String league, String homeTeam, String awayTeam, String score,
                            String halfTimeScore, String predictedResult, int predictedProbability, boolean resultHit, int picks, int pickHits,
                            boolean hadAbsences, AccuracyTopPick topPick) {
}
