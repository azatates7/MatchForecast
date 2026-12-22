package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;
import java.util.function.Function;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.StatMetric;

/**
 * Tahmin listesine girebilecek seçenekler; v1'deki ForecastCatalog ile aynı liste, sıra, id ve adlar (sonuçlandırma pazar ve seçim adlarıyla yapılır).
 * Korner, kırmızı kart ve penaltı bilerek listede yoktur; istatistik tablosunda ve sonuç bölümünde gösterilir.
 * Etiketler iki dillidir (MS = maç sonucu, ÇŞ = çifte şans, KG = karşılıklı gol, İY = ilk yarı, 2Y = ikinci yarı).
 */
public final class ForecastCatalog {

    /**
     * Karşılıklı gol grubu; seçimde ayrı alt sınır uygulanır (bttsMinProbability).
     */
    public static final String BOTH_TEAMS_SCORE_GROUP = "BothTeamsScore";

    /**
     * Bir seçenek.
     *
     * @param id "{marketId}.{sıra}"
     * @param marketId Pazar numarası (API-Football numaraları korunur, yeni pazarlar 100 ve üstü)
     * @param market Pazar adı
     * @param selection Seçim adı
     * @param label Ekrandaki adı
     * @param group Aynı gruptan en fazla bir seçenek seçilir
     * @param reasonFrom Gerekçesi bu metriklerin gerekçelerinden oluşur
     * @param probability Projeksiyondan olasılık; gerekli metrik yoksa null döner ve seçenek aday olmaz
     */
    public record CatalogOption(String id, int marketId, String market, String selection, LocalizedText label, String group,
                                List<StatMetric> reasonFrom, Function<MatchProjection, Double> probability) {
    }

    private record Choice(String selection, LocalizedText label, Function<MatchProjection, Double> probability) {
    }

    /**
     * Katalog (sıra, eşit olasılıkta seçim önceliğidir).
     */
    public static final List<CatalogOption> OPTIONS = build();

    private ForecastCatalog() {
    }

    private static List<CatalogOption> build() {
        List<CatalogOption> list = new ArrayList<>();
        List<StatMetric> goals = List.of(StatMetric.HomeGoals, StatMetric.AwayGoals);

        add(list, 1, "Match Winner", "MatchWinner", goals,
            new Choice("Home", new LocalizedText("MS 1", "FT 1"), p -> p.result().home()),
            new Choice("Draw", new LocalizedText("MS X", "FT X"), p -> p.result().draw()),
            new Choice("Away", new LocalizedText("MS 2", "FT 2"), p -> p.result().away()));

        add(list, 12, "Double Chance", "DoubleChance", goals,
            new Choice("Home/Draw", new LocalizedText("ÇŞ 1X", "DC 1X"), p -> p.result().home() + p.result().draw()),
            new Choice("Home/Away", new LocalizedText("ÇŞ 12", "DC 12"), p -> p.result().home() + p.result().away()),
            new Choice("Draw/Away", new LocalizedText("ÇŞ X2", "DC X2"), p -> p.result().draw() + p.result().away()));

        addLines(list, 5, "Goals Over/Under", StatMetric.TotalGoals, "", "", "1.5", "2.5", "3.5");

        add(list, 8, "Both Teams Score", BOTH_TEAMS_SCORE_GROUP, goals,
            new Choice("Yes", new LocalizedText("KG Var", "BTTS Yes"), MatchProjection::bothTeamsScore),
            new Choice("No", new LocalizedText("KG Yok", "BTTS No"), p -> 1 - p.bothTeamsScore()));

        List<StatMetric> firstHalfGoals = List.of(StatMetric.FirstHalfGoals);
        add(list, 13, "First Half Winner", "FirstHalfWinner", firstHalfGoals,
            new Choice("Home", new LocalizedText("İY 1", "HT 1"), p -> p.firstHalf() == null ? null : p.firstHalf().home()),
            new Choice("Draw", new LocalizedText("İY X", "HT X"), p -> p.firstHalf() == null ? null : p.firstHalf().draw()),
            new Choice("Away", new LocalizedText("İY 2", "HT 2"), p -> p.firstHalf() == null ? null : p.firstHalf().away()));

        // İlk yarıda gol olur / olmaz (İY 0.5 Üst / Alt): ayrı grupta, İY 1.5 ile birlikte seçilebilir; pazar ve seçim adları sonuçlandırma için v1 ile aynı.
        BigDecimal half = new BigDecimal("0.5");
        add(list, 106, "Goals Over/Under First Half", "FirstHalfGoal", firstHalfGoals,
            new Choice("Over 0.5", new LocalizedText("İY gol olur", "HT goal: Yes"), p -> p.over(StatMetric.FirstHalfGoals, half)),
            new Choice("Under 0.5", new LocalizedText("İY gol olmaz", "HT goal: No"), p -> complement(p.over(StatMetric.FirstHalfGoals, half))));
        addLines(list, 6, "Goals Over/Under First Half", StatMetric.FirstHalfGoals, "İY ", "HT ", "1.5");
        addLines(list, 105, "Goals Over/Under Second Half", StatMetric.SecondHalfGoals, "2Y ", "2H ", "0.5", "1.5");
        addLines(list, 103, "Home Team Goals", StatMetric.HomeGoals, "Ev ", "Home ", "0.5", "1.5");
        addLines(list, 104, "Away Team Goals", StatMetric.AwayGoals, "Dep ", "Away ", "0.5", "1.5");
        addLines(list, 102, "Yellow Cards Over/Under", StatMetric.YellowCards, "Sarı kart ", "Yellow cards ", "3.5", "4.5", "5.5");

        return List.copyOf(list);
    }

    private static void add(List<CatalogOption> list, int marketId, String market, String group, List<StatMetric> reasonFrom,
                            Choice... choices) {
        for (int i = 0; i < choices.length; i++) {
            Choice choice = choices[i];
            list.add(new CatalogOption(marketId + "." + (i + 1), marketId, market, choice.selection(), choice.label(), group, reasonFrom,
                choice.probability()));
        }
    }

    // Her çizgi için önce Üst, sonra Alt seçeneği eklenir. Türkçe: "İY 1.5 Üst", İngilizce: "HT Over 1.5"; grup metriğin adıdır.
    private static void addLines(List<CatalogOption> list, int marketId, String market, StatMetric metric, String trPrefix, String enPrefix,
                                 String... lines) {
        List<Choice> choices = new ArrayList<>();
        for (String text : lines) {
            BigDecimal line = new BigDecimal(text);
            choices.add(new Choice("Over " + text, new LocalizedText(trPrefix + text + " Üst", enPrefix + "Over " + text), p -> p.over(metric, line)));
            choices.add(new Choice("Under " + text, new LocalizedText(trPrefix + text + " Alt", enPrefix + "Under " + text),
                p -> complement(p.over(metric, line))));
        }

        add(list, marketId, market, metric.name(), List.of(metric), choices.toArray(Choice[]::new));
    }

    private static Double complement(Double probability) {
        return probability == null ? null : 1 - probability;
    }
}