package com.matchforecast.backendv2.models.response.accuracy;

/**
 * @param key WithAbsences / WithoutAbsences
 * @param matches Maç
 * @param resultHits Maç sonucu tutan
 * @param resultAccuracy Maç sonucu isabeti
 * @param picks Seçilmiş tahmin
 * @param pickHits Tutan
 * @param pickHitRate İsabet
 */
public record AccuracyGroup(String key, int matches, int resultHits, Double resultAccuracy, int picks, int pickHits, Double pickHitRate) {
}
