package com.matchforecast.backendv2.models.response.match;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * @param rank Sıra
 * @param label Etiket
 * @param market Pazar
 * @param selection Seçim
 * @param confidence Güven (%)
 * @param hit Tuttu mu; sonuçlanmadıysa null
 */
public record SettledPick(int rank, LocalizedText label, String market, String selection, int confidence, Boolean hit) {
}
