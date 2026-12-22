package com.matchforecast.backendv2.models.response.accuracy;

import com.fasterxml.jackson.annotation.JsonProperty;

/**
 * @param forecasts Dönemdeki tahmin
 * @param evaluated Değerlendirilen
 * @param pending Sonucu bekleyen
 * @param voided Ertelenen / iptal (JSON'da "void")
 * @param excluded Dışarıda kalan (maç başladıktan sonra üretilmiş ya da okunamayan)
 * @param resultHits Maç sonucu tutan
 * @param resultAccuracy Maç sonucu isabeti (%)
 * @param brierScore Ortalama Brier
 * @param picks Seçilmiş tahmin
 * @param pickHits Tutan
 * @param pickHitRate Seçilmiş tahmin isabeti (%)
 * @param averageConfidence Ortalama güven
 * @param unsettledPicks Karar verilemeyen
 */
public record AccuracyTotals(int forecasts, int evaluated, int pending, @JsonProperty("void") int voided, int excluded, int resultHits,
                             Double resultAccuracy, Double brierScore, int picks, int pickHits, Double pickHitRate, Double averageConfidence,
                             int unsettledPicks) {
}
