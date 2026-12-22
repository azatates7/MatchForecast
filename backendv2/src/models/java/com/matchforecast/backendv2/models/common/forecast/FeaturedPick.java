package com.matchforecast.backendv2.models.common.forecast;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * Maçın en olası tahmini.
 *
 * @param label Adı
 * @param confidence Olasılığı (%)
 */
public record FeaturedPick(LocalizedText label, int confidence) {
}
