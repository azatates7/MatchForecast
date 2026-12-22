package com.matchforecast.backendv2.forecasts.engine;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

/**
 * Tahmin hesaplarının kayıtları; v1'deki MatchForecast.Models tipleriyle aynı alanlar.
 * Alan adları forecasts.result_json'daki camelCase adlarla birebir aynıdır, böylece v2'nin ürettiği tahmin v1 ekranlarında da okunur.
 */
public final class ForecastModels {

    private ForecastModels() {
    }

    /**
     * Modelin döndürdüğü JSON; olasılık içermez, yalnızca beklenen değerler ve gerekçeler.
     *
     * @param summary Türkçe özet
     * @param summaryEn İngilizce özet
     * @param homeGoals Ev sahibi gol beklentisi
     * @param awayGoals Deplasman gol beklentisi
     * @param firstHalfGoals İlk yarı toplam gol beklentisi
     * @param corners Toplam korner beklentisi
     * @param yellowCards Toplam sarı kart beklentisi
     * @param redCards Toplam kırmızı kart beklentisi
     * @param penalties Toplam penaltı beklentisi
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record AiStatsResponse(String summary, String summaryEn, AiMetric homeGoals, AiMetric awayGoals, AiMetric firstHalfGoals,
                                  AiMetric corners, AiMetric yellowCards, AiMetric redCards, AiMetric penalties) {
    }

    /**
     * @param expected Beklenen değer (λ)
     * @param reasoning Türkçe gerekçe
     * @param reasoningEn İngilizce gerekçe
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record AiMetric(Double expected, String reasoning, String reasoningEn) {
    }

    /**
     * Yuvarlanmamış 1 / X / 2 olasılıkları (toplam 1).
     *
     * @param home Ev sahibi
     * @param draw Beraberlik
     * @param away Deplasman
     */
    public record ThreeWay(double home, double draw, double away) {
    }
}