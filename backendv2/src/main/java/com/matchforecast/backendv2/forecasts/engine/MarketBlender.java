package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.MarketComparison;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.MarketLine;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.StatMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.ThreeWay;
import com.matchforecast.backendv2.matches.MatchData.MarketOdds;
import com.matchforecast.backendv2.matches.MatchData.MarketPrice;

/**
 * Model olasılıklarını bahis piyasasıyla karşılaştırır ve harmanlar; v1'deki MarketBlender.
 * Harman = (1 - w) × model + w × piyasa (w = marketWeight).
 * Maç sonu pazarları yalnızca gösterilir; ilk yarı sonucu (İY 1 / X / 2) ise tahmine uygulanır, çünkü model ilk yarıyı tek bir gol beklentisinden türetir.
 */
public final class MarketBlender {

    private MarketBlender() {
    }

    /**
     * Model ve piyasa karşılaştırması.
     *
     * @param projection Projeksiyon
     * @param odds Oranlar; null olabilir
     * @param weight Piyasa payı (0-1)
     * @return Karşılaştırma; oran yoksa null
     */
    public static MarketComparison compare(MatchProjection projection, MarketOdds odds, double weight) {
        if (odds == null || odds.bookmakers() == 0) {
            return null;
        }

        ThreeWay firstHalf = projection.firstHalf();
        List<MarketLine> lines = new ArrayList<>();
        add(lines, "home", projection.result().home(), odds.home(), weight);
        add(lines, "draw", projection.result().draw(), odds.draw(), weight);
        add(lines, "away", projection.result().away(), odds.away(), weight);
        add(lines, "over25", projection.over(StatMetric.TotalGoals, new BigDecimal("2.5")), odds.over25(), weight);
        add(lines, "bttsYes", projection.bothTeamsScore(), odds.bttsYes(), weight);
        add(lines, "fhHome", firstHalf == null ? null : firstHalf.home(), odds.firstHalfHome(), weight);
        add(lines, "fhDraw", firstHalf == null ? null : firstHalf.draw(), odds.firstHalfDraw(), weight);
        add(lines, "fhAway", firstHalf == null ? null : firstHalf.away(), odds.firstHalfAway(), weight);

        return lines.isEmpty() ? null : new MarketComparison(odds.bookmakers(), (int) Math.rint(weight * 100), lines, null);
    }

    /**
     * İlk yarı 1 / X / 2'yi piyasayla harmanlar ve projeksiyona yazar (tahmin seçimi ve ekrandaki İY yüzdeleri bununla yapılır).
     * Piyasada üç seçeneğin de oranı yoksa, modelde ilk yarı yoksa ya da pay 0 ise projeksiyon değişmez.
     * İlk yarı gol dağılımı ve muhtemel İY skorları modelden kalır.
     *
     * @param projection Projeksiyon
     * @param odds Oranlar; null olabilir
     * @param weight Piyasa payı (0-1)
     * @return Harmanlanmış projeksiyon
     */
    public static MatchProjection blendFirstHalf(MatchProjection projection, MarketOdds odds, double weight) {
        ThreeWay model = projection.firstHalf();
        if (model == null || odds == null || odds.firstHalfHome() == null || odds.firstHalfDraw() == null || odds.firstHalfAway() == null
            || weight <= 0) {
            return projection;
        }

        double home = mix(model.home(), odds.firstHalfHome(), weight);
        double draw = mix(model.draw(), odds.firstHalfDraw(), weight);
        double away = mix(model.away(), odds.firstHalfAway(), weight);
        double total = home + draw + away;
        ThreeWay blended = new ThreeWay(home / total, draw / total, away / total);

        return new MatchProjection(projection.lambdas(), projection.reasons(), projection.result(), projection.bothTeamsScore(), blended,
            projection.outcomes().withFirstHalf(PoissonMath.toPercents(blended)), projection.stats(), projection.distributions());
    }

    private static double mix(double model, MarketPrice price, double weight) {
        return (1 - weight) * model + weight * price.probability();
    }

    private static void add(List<MarketLine> lines, String key, Double model, MarketPrice market, double weight) {
        if (model == null || market == null) {
            return;
        }

        double blended = mix(model, market, weight);
        lines.add(new MarketLine(key, percent(model), percent(market.probability()), percent(blended), market.averageOdd()));
    }

    // V1'de yuvarlama sıfırdan uzağa; olasılıklar negatif olmadığı için yarım yukarı ile aynı.
    private static int percent(double probability) {
        return (int) Math.round(probability * 100);
    }
}