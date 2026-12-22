package com.matchforecast.backendv2.models.response.accuracy;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * @param market Tür
 * @param label Ekrandaki ad
 * @param picks Tahmin
 * @param hitRate İsabet
 */
public record AccuracySummaryMarket(String market, LocalizedText label, int picks, Double hitRate) {
}
