package com.matchforecast.backendv2.models.common.forecast;

import java.math.BigDecimal;

/**
 * Bir Alt / Üst çizgisinin olasılıkları (%); over + under her zaman 100.
 *
 * @param line Çizgi (ör. 2.5)
 * @param over Üst
 * @param under Alt
 */
public record LineProbability(BigDecimal line, int over, int under) {
}
