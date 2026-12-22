package com.matchforecast.backendv2.models.response.accuracy;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * @param market Tür (Match Winner...)
 * @param label Ekrandaki ad
 * @param picks Tahmin
 * @param hits Tutan
 * @param hitRate İsabet (%)
 * @param averageConfidence Ortalama güven
 * @param brier Ortalama Brier
 */
public record AccuracyMarket(String market, LocalizedText label, int picks, int hits, Double hitRate, Double averageConfidence, Double brier) {
}
