package com.matchforecast.backendv2.forecasts.engine;

import java.util.Map;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;

/**
 * Testlerde ortak örnek maç ve ayarlar; v1'deki PredictionSelectorTests ile aynı değerler, böylece beklenen sonuçlar v1 testleriyle karşılaştırılabilir.
 */
public final class EngineSamples {

    private EngineSamples() {
    }

    /**
     * V1'deki ForecastOptions sınıfının varsayılanları (testler bunlarla yazıldı; canlıda maxPickProbability 98).
     *
     * @param predictionCount Tahmin sayısı
     * @param minPick Bandın alt sınırı
     * @param maxPick Bandın üst sınırı
     * @return Ayarlar
     */
    public static ForecastProperties options(int predictionCount, int minPick, int maxPick) {
        return options(predictionCount, minPick, maxPick, Map.of(), -0.10, 40, 20);
    }

    /**
     * @param predictionCount Tahmin sayısı
     * @param minPick Bandın alt sınırı
     * @param maxPick Bandın üst sınırı
     * @param groupMinimums Gruba özel alt sınırlar
     * @param rho Dixon-Coles düzeltmesi
     * @param cornersDispersion Korner dağılım parametresi
     * @param yellowCardsDispersion Sarı kart dağılım parametresi
     * @return Diğer değerleri v1 varsayılanı olan ayarlar
     */
    static ForecastProperties options(int predictionCount, int minPick, int maxPick, Map<String, Integer> groupMinimums, double rho,
                                      double cornersDispersion, double yellowCardsDispersion) {
        return new ForecastProperties(predictionCount, minPick, maxPick, 51, 52, groupMinimums, true, 60, 30, 50, 6, 6, true, 0.2, 4, 20,
            true, 240, 0.6, 0.3, 0.3, 20, 0.25, 0.2, 0.05, 0.1, 0.2, 0.04, 0.25, 0.15, true, rho, cornersDispersion, yellowCardsDispersion, true, 0.5, 0.2, 5, 4, 20, 10, 1.5, 1.5);
    }

    static ForecastProperties options() {
        return options(5, 55, 92);
    }

    static AiStatsResponse sample(Double home, Double away, Double firstHalf, Double corners, Double yellow, Double red, Double penalties) {
        return new AiStatsResponse("Dengeli maç.", "Balanced match.",
            new AiMetric(home, "Ev sahibi içeride etkili.", "Strong at home."),
            new AiMetric(away, "Deplasman hücumu zayıf.", "Weak away attack."),
            new AiMetric(firstHalf, "İlk yarı temkinli.", null),
            new AiMetric(corners, "Kanat oyunu.", null),
            new AiMetric(yellow, "Sert maç.", null),
            new AiMetric(red, "Lig ortalaması.", null),
            penalties == null ? null : new AiMetric(penalties, "Hakem sık penaltı veriyor.", null));
    }

    static AiStatsResponse sample() {
        return sample(1.6, 1.0, 1.1, 10.2, 4.6, 0.2, null);
    }
}