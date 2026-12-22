package com.matchforecast.backendv2.models.response.accuracy;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * Maçın öne çıkan tahmini ve sonucu; v1'deki AccuracyTopPick.
 *
 * @param label Tahminin adı ("2,5 gol üstü")
 * @param confidence Güven (%)
 * @param hit Tuttu mu
 */
public record AccuracyTopPick(LocalizedText label, int confidence, boolean hit) {
}
