package com.matchforecast.backendv2.ask;

import java.math.BigDecimal;
import java.util.List;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.OutcomeProbabilities;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.fasterxml.jackson.annotation.JsonIgnoreProperties;

/**
 * Tahmin JSON'unun (forecasts.result_json) sohbette kullanılan kısmı.
 *
 * @param match Maç
 * @param summary Yorum
 * @param outcomes Sonuç olasılıkları
 * @param stats İstatistik beklentileri
 * @param predictions Seçilen tahminler, en güçlüsü önce
 * @param absences Eksikler, form ve hakem; yoksa null
 * @param lineups İlk 11'ler; yoksa null
 * @param lineupsAfterForecast Resmi 11 tahminden sonra açıklandıysa true
 */
@JsonIgnoreProperties(ignoreUnknown = true)
public record AskForecast(MatchSummary match, LocalizedText summary, OutcomeProbabilities outcomes, List<Stat> stats, List<Pick> predictions,
                          Absences absences, List<Lineup> lineups, Boolean lineupsAfterForecast) {

    /**
     * Kayıtta olmayan listeler boş sayılır.
     */
    public AskForecast {
        summary = summary == null ? LocalizedText.EMPTY : summary;
        stats = stats == null ? List.of() : stats;
        predictions = predictions == null ? List.of() : predictions;
        lineups = lineups == null ? List.of() : lineups;
    }

    /**
     * @param metric İstatistik adı (ör. "Corners")
     * @param expected Beklenen değer
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Stat(String metric, BigDecimal expected) {
    }

    /**
     * @param label Tahminin adı
     * @param confidence Olasılığı (%)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Pick(LocalizedText label, int confidence) {
    }

    /**
     * @param players Eksik oyuncular
     * @param form Takımların formu
     * @param referee Hakem; bilinmiyorsa null
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Absences(List<MissingPlayer> players, List<Form> form, Named referee) {

        /**
         * Kayıtta olmayan listeler boş sayılır.
         */
        public Absences {
            players = players == null ? List.of() : players;
            form = form == null ? List.of() : form;
        }
    }

    /**
     * @param team Takım
     * @param player Oyuncu
     * @param reason Neden
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record MissingPlayer(String team, String player, LocalizedText reason) {
    }

    /**
     * @param team Takım
     * @param last5 Son maçlar (en yeni önce)
     * @param leaguePosition Lig sırası
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Form(String team, String last5, Integer leaguePosition) {
    }

    /**
     * @param team Takım
     * @param kind Official (resmi) / Probable (muhtemel)
     * @param players Oyuncular
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Lineup(String team, String kind, List<Named> players) {

        /**
         * Kayıtta olmayan oyuncu listesi boş sayılır.
         */
        public Lineup {
            players = players == null ? List.of() : players;
        }
    }

    /**
     * @param name Oyuncu ya da hakem adı
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Named(String name) {
    }
}
