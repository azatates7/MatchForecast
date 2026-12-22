package com.matchforecast.backendv2.models.response.accuracy;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * @param key result / over25 / bttsYes
 * @param label Ekrandaki ad
 * @param matches Maç
 * @param model Model Brier
 * @param market Piyasa Brier
 * @param blended Harman Brier
 */
public record AccuracySource(String key, LocalizedText label, int matches, double model, double market, double blended) {
}
