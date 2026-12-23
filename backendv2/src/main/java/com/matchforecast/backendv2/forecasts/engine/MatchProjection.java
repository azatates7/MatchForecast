package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.ThreeWay;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.OutcomeProbabilities;
import com.matchforecast.backendv2.models.common.forecast.StatMetric;
import com.matchforecast.backendv2.models.common.forecast.StatProjection;

/**
 * Doğrulanmış λ'lar ve bunlardan türetilen tüm olasılıklar; v1'deki MatchProjection.
 * Result / bothTeamsScore / firstHalf yuvarlanmamış değerlerdir, tahmin seçimi bunlarla yapılır; ekrandaki yüzdeler outcomes ve stats içindedir.
 *
 * @param lambdas Metrik başına beklenen değer
 * @param reasons Metrik başına gerekçe
 * @param result Maç sonucu olasılıkları
 * @param bothTeamsScore Karşılıklı gol olasılığı
 * @param firstHalf İlk yarı sonucu olasılıkları; ilk yarı beklentisi yoksa null
 * @param outcomes Ekrandaki sonuç yüzdeleri
 * @param stats İstatistik tablosu
 * @param distributions Metrik başına dağılım
 */
public record MatchProjection(Map<StatMetric, Double> lambdas, Map<StatMetric, LocalizedText> reasons, ThreeWay result, double bothTeamsScore,
                              ThreeWay firstHalf, OutcomeProbabilities outcomes, List<StatProjection> stats,
                              Map<StatMetric, CountDistribution> distributions) {

    /**
     * @param newOutcomes Ekrandaki sonuç yüzdeleri
     * @return Sonuç yüzdeleri değiştirilmiş kopya
     */
    public MatchProjection withOutcomes(OutcomeProbabilities newOutcomes) {
        return new MatchProjection(lambdas, reasons, result, bothTeamsScore, firstHalf, newOutcomes, stats, distributions);
    }

    /**
     * Metriğin çizgiyi geçme olasılığı.
     *
     * @param metric Metrik
     * @param line Çizgi
     * @return Olasılık; metriğin dağılımı yoksa null
     */
    public Double over(StatMetric metric, BigDecimal line) {
        CountDistribution distribution = distributions.get(metric);

        return distribution == null ? null : distribution.over(line);
    }
}