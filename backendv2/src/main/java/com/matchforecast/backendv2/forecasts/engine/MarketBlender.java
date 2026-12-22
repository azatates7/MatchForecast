package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.MarketComparison;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.MarketLine;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.StatMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.ThreeWay;
import com.matchforecast.backendv2.matches.MatchData.MarketOdds;
import com.matchforecast.backendv2.matches.MatchData.MarketPrice;

/**
 * Model olasılıklarını bahis piyasasıyla karşılaştırır ve harmanlar; v1'deki MarketBlender.
 * Harman = (1 - w) × model + w × piyasa (w = marketWeight).
 * - Maç sonu: gol beklentileri piyasanın beklentisiyle küçük ağırlıkla karıştırılır (blendGoals, resultMarketWeight); 1 / X / 2, alt / üst, KG ve muhtemel skorlar hep aynı beklentiden çıktığı için tutarlı kalır. Karşılaştırma tablosu harmanlanmamış modeli gösterir.
 * - İlk yarı sonucu (İY 1 / X / 2) doğrudan harmanlanır (blendFirstHalf), çünkü model ilk yarıyı tek bir gol beklentisinden türetir.
 */
public final class MarketBlender {

    private static final BigDecimal OVER_LINE = new BigDecimal("2.5");

    private MarketBlender() {
    }

    /**
     * Ev / deplasman gol beklentisi.
     *
     * @param home Ev sahibi
     * @param away Deplasman
     */
    public record Goals(double home, double away) {
    }

    /**
     * Modelin ev / deplasman gol beklentisini piyasanın beklentisiyle (marketGoals) geometrik olarak karıştırır.
     * İlk yarı golü toplam golle aynı oranda ölçeklenir.
     *
     * @param response Modelin (veriye bağlanmış) cevabı
     * @param odds Piyasa oranları; null olabilir
     * @param weight Piyasanın ağırlığı (0-1)
     * @param rho Skor tablosu düzeltmesi (dixonColesRho)
     * @return Karıştırılmış cevap; maç sonucu oranı yoksa ya da ağırlık 0 ise aynı nesne
     */
    public static AiStatsResponse blendGoals(AiStatsResponse response, MarketOdds odds, double weight, double rho) {
        Double home = response.homeGoals() == null ? null : response.homeGoals().expected();
        Double away = response.awayGoals() == null ? null : response.awayGoals().expected();
        if (weight <= 0 || home == null || away == null || home <= 0 || away <= 0) {
            return response;
        }

        Goals market = marketGoals(odds, rho);
        if (market == null) {
            return response;
        }

        double share = Math.min(weight, 1);
        double newHome = Math.pow(home, 1 - share) * Math.pow(market.home(), share);
        double newAway = Math.pow(away, 1 - share) * Math.pow(market.away(), share);
        AiMetric firstHalf = response.firstHalfGoals();
        if (firstHalf != null && firstHalf.expected() != null) {
            firstHalf = withExpected(firstHalf, firstHalf.expected() * (newHome + newAway) / (home + away));
        }

        return new AiStatsResponse(response.summary(), response.summaryEn(), withExpected(response.homeGoals(), newHome),
            withExpected(response.awayGoals(), newAway), firstHalf, response.corners(), response.yellowCards(), response.redCards(), response.penalties());
    }

    /**
     * Piyasa olasılıklarını (1 / X / 2, varsa 2,5 üst ve KG) en iyi açıklayan ev / deplasman gol beklentisi.
     *
     * @param odds Piyasa oranları; null olabilir
     * @param rho Skor tablosu düzeltmesi
     * @return Gol beklentileri; maç sonucu oranlarından biri yoksa null
     */
    public static Goals marketGoals(MarketOdds odds, double rho) {
        if (odds == null || odds.home() == null || odds.draw() == null || odds.away() == null) {
            return null;
        }

        // Adım küçülterek arama: iki bilinmeyen için yeterli ve her zaman aynı sonucu verir.
        Goals best = new Goals(1.4, 1.2);
        double error = error(best, odds, rho);
        for (double step = 0.4; step > 0.005; step /= 2) {
            double[][] moves = {{step, 0}, {-step, 0}, {0, step}, {0, -step}, {step, step}, {-step, -step}, {step, -step}, {-step, step}};
            boolean improved = true;
            while (improved) {
                improved = false;
                for (double[] move : moves) {
                    Goals next = new Goals(best.home() + move[0], best.away() + move[1]);
                    if (next.home() < 0.1 || next.home() > 5 || next.away() < 0.1 || next.away() > 5) {
                        continue;
                    }

                    double nextError = error(next, odds, rho);
                    if (nextError < error) {
                        best = next;
                        error = nextError;
                        improved = true;
                    }
                }
            }
        }

        return best;
    }

    private static double error(Goals goals, MarketOdds odds, double rho) {
        ScoreMatrix scores = new ScoreMatrix(goals.home(), goals.away(), Math.max(-0.2, Math.min(0, rho)));
        ThreeWay result = scores.outcome();

        return square(result.home(), odds.home()) + square(result.draw(), odds.draw()) + square(result.away(), odds.away())
            + (odds.over25() == null ? 0 : square(scores.total().over(OVER_LINE), odds.over25()))
            + (odds.bttsYes() == null ? 0 : square(scores.bothTeamsScore(), odds.bttsYes()));
    }

    private static double square(double model, MarketPrice price) {
        return Math.pow(model - price.probability(), 2);
    }

    private static AiMetric withExpected(AiMetric metric, double expected) {
        return new AiMetric(PoissonMath.round(expected, 2), metric.reasoning(), metric.reasoningEn());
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
        add(lines, "over25", projection.over(StatMetric.TotalGoals, OVER_LINE), odds.over25(), weight);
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