package com.matchforecast.backendv2.models.response.accuracy;

/**
 * @param version Tahmin sürümü
 * @param matches Maç
 * @param picks Seçilmiş tahmin
 * @param hits Tutan
 * @param hitRate İsabet
 * @param averageConfidence Ortalama güven
 * @param brier Ortalama Brier
 */
public record AccuracyVersion(String version, int matches, int picks, int hits, Double hitRate, Double averageConfidence, Double brier) {
}
