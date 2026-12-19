package com.matchforecast.backendv2.forecasts.engine;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;

/**
 * Testlerde ortak örnek maç ve ayarlar; v1'deki PredictionSelectorTests ile aynı değerler, böylece beklenen sonuçlar v1 testleriyle karşılaştırılabilir.
 */
final class EngineSamples {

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
    static ForecastProperties options(int predictionCount, int minPick, int maxPick) {
        return new ForecastProperties(predictionCount, minPick, maxPick, 51, 52, -0.10, 40, 20, true, 0.5, 5, 4, 20, 10, 1.5, 1.5);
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