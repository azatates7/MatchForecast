package com.matchforecast.backendv2.models.common.forecast;

import java.math.BigDecimal;
import java.util.List;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * Bir maç istatistiğinin tahmini.
 *
 * @param metric İstatistik
 * @param label Ekrandaki adı
 * @param expected Beklenen değer (λ)
 * @param rangeMin Dağılımın 10. yüzdeliği
 * @param rangeMax Dağılımın 90. yüzdeliği
 * @param lines Alt / Üst çizgileri; korner için boş
 * @param reasoning Gerekçe
 */
public record StatProjection(StatMetric metric, LocalizedText label, BigDecimal expected, int rangeMin, int rangeMax, List<LineProbability> lines,
                             LocalizedText reasoning) {
}
