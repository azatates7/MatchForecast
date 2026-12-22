package com.matchforecast.backendv2.models.response.accuracy;

/**
 * @param from Aralık başı
 * @param to Aralık sonu
 * @param picks Tahmin
 * @param hits Tutan
 * @param hitRate İsabet (%)
 * @param averageConfidence Ortalama güven
 */
public record AccuracyBucket(int from, int to, int picks, int hits, Double hitRate, Double averageConfidence) {
}
