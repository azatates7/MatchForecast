package com.matchforecast.backendv2.forecasts.engine;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.text.DecimalFormat;
import java.text.DecimalFormatSymbols;
import java.util.Arrays;
import java.util.EnumMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.ThreeWay;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.LineProbability;
import com.matchforecast.backendv2.models.common.forecast.OutcomeProbabilities;
import com.matchforecast.backendv2.models.common.forecast.ScoreChance;
import com.matchforecast.backendv2.models.common.forecast.StatMetric;
import com.matchforecast.backendv2.models.common.forecast.StatProjection;
import com.matchforecast.backendv2.web.Lang;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.http.HttpStatus;

/**
 * Model çıktısını doğrular ve olasılıklara çevirir; v1'deki ProjectionBuilder ile aynı kurallar.
 * - Ev veya deplasman gol beklentisi yoksa tahmin üretilemez (1X2, KG ve toplam gol bunlara bağlı) => ForecastException.
 * - Diğer metriklerden biri eksik / geçersizse yalnızca o metrik atlanır; varsayılan değer uydurulmaz.
 * - Negatif değerler 0'a, aşırı değerler ayarlardaki üst sınırlara çekilir; ilk yarı golü toplamı geçemez.
 * Dağılımlar: ev / deplasman gol => Poisson, toplam, ilk yarı ve ikinci yarı gol => Dixon-Coles skor tablosu, korner / sarı kart => negatif binom, kırmızı kart ve penaltı => Poisson.
 */
public final class ProjectionBuilder {

    /**
     * Muhtemel skor sayısı; tek skorun olasılığı düşüktür (genelde %10-15), kesin skor tahmini değildir.
     */
    public static final int LIKELY_SCORE_COUNT = 3;

    private static final Logger log = LoggerFactory.getLogger(ProjectionBuilder.class);

    private record MetricDef(StatMetric metric, LocalizedText label, List<BigDecimal> lines) {
    }

    // Sıra, ekrandaki istatistik tablosunun sırasıdır. Korner için çizgi yoktur: yalnızca beklenen sayı ve aralık gösterilir.
    private static final List<MetricDef> DEFS = List.of(
        new MetricDef(StatMetric.HomeGoals, new LocalizedText("Ev sahibi gol", "Home goals"), lines("0.5", "1.5")),
        new MetricDef(StatMetric.AwayGoals, new LocalizedText("Deplasman gol", "Away goals"), lines("0.5", "1.5")),
        new MetricDef(StatMetric.TotalGoals, new LocalizedText("Toplam gol", "Total goals"), lines("1.5", "2.5", "3.5")),
        new MetricDef(StatMetric.FirstHalfGoals, new LocalizedText("İlk yarı gol", "First-half goals"), lines("0.5", "1.5")),
        new MetricDef(StatMetric.SecondHalfGoals, new LocalizedText("İkinci yarı gol", "Second-half goals"), lines("0.5", "1.5")),
        new MetricDef(StatMetric.Corners, new LocalizedText("Korner", "Corners"), List.of()),
        new MetricDef(StatMetric.YellowCards, new LocalizedText("Sarı kart", "Yellow cards"), lines("3.5", "4.5", "5.5")),
        new MetricDef(StatMetric.RedCards, new LocalizedText("Kırmızı kart", "Red cards"), lines("0.5")),
        new MetricDef(StatMetric.Penalties, new LocalizedText("Penaltı", "Penalties"), lines("0.5")));

    private ProjectionBuilder() {
    }

    /**
     * Model çıktısından projeksiyon üretir.
     *
     * @param ai Model çıktısı
     * @param options Tahmin ayarları
     * @return Projeksiyon
     * @throws ForecastException Ev veya deplasman gol beklentisi yoksa
     */
    public static MatchProjection build(AiStatsResponse ai, ForecastProperties options) {
        Map<StatMetric, Double> lambdas = new EnumMap<>(StatMetric.class);
        Map<StatMetric, LocalizedText> reasons = new EnumMap<>(StatMetric.class);

        take(lambdas, reasons, StatMetric.HomeGoals, ai.homeGoals(), options.maxTeamGoals());
        take(lambdas, reasons, StatMetric.AwayGoals, ai.awayGoals(), options.maxTeamGoals());
        take(lambdas, reasons, StatMetric.FirstHalfGoals, ai.firstHalfGoals(), options.maxFirstHalfGoals());
        take(lambdas, reasons, StatMetric.Corners, ai.corners(), options.maxCorners());
        take(lambdas, reasons, StatMetric.YellowCards, ai.yellowCards(), options.maxYellowCards());
        take(lambdas, reasons, StatMetric.RedCards, ai.redCards(), options.maxRedCards());
        take(lambdas, reasons, StatMetric.Penalties, ai.penalties(), options.maxPenalties());

        Double home = lambdas.get(StatMetric.HomeGoals);
        Double away = lambdas.get(StatMetric.AwayGoals);
        if (home == null || away == null) {
            log.warn("AI response is missing home/away goal expectations; forecast cannot be built.");
            throw new ForecastException(HttpStatus.BAD_GATEWAY, Lang.t(
                "Yapay zeka cevabı okunamadı, tekrar deneyin.", "The AI response could not be read, please try again."));
        }

        double total = round2(home + away);
        lambdas.put(StatMetric.TotalGoals, total);
        reasons.put(StatMetric.TotalGoals, join(reasons.get(StatMetric.HomeGoals), reasons.get(StatMetric.AwayGoals)));

        double rho = Math.max(-0.2, Math.min(0, options.dixonColesRho()));
        ScoreMatrix scores = new ScoreMatrix(home, away, rho);
        ThreeWay result = scores.outcome();
        double bothTeamsScore = scores.bothTeamsScore();

        Map<StatMetric, CountDistribution> distributions = new EnumMap<>(StatMetric.class);
        distributions.put(StatMetric.HomeGoals, CountDistribution.poisson(home));
        distributions.put(StatMetric.AwayGoals, CountDistribution.poisson(away));
        distributions.put(StatMetric.TotalGoals, scores.total());

        ThreeWay firstHalf = null;
        List<ScoreChance> likelyFirstHalf = null;
        Double firstHalfLambda = lambdas.get(StatMetric.FirstHalfGoals);
        if (firstHalfLambda != null) {
            double fh = Math.min(firstHalfLambda, total);
            lambdas.put(StatMetric.FirstHalfGoals, fh);
            // İlk yarı golü takımlara tam maçtaki gol beklentisi oranında bölünür.
            double homeShare = total > 0 ? home / total : 0.5;
            ScoreMatrix firstHalfScores = new ScoreMatrix(fh * homeShare, fh * (1 - homeShare), rho);
            firstHalf = firstHalfScores.outcome();
            likelyFirstHalf = likelyScores(firstHalfScores);
            distributions.put(StatMetric.FirstHalfGoals, firstHalfScores.total());

            // İkinci yarı = toplam − ilk yarı; modelden ayrıca istenmez ki ilk yarı + ikinci yarı her zaman toplam gol beklentisine eşit kalsın.
            double sh = round2(Math.max(total - fh, 0));
            lambdas.put(StatMetric.SecondHalfGoals, sh);
            reasons.put(StatMetric.SecondHalfGoals, secondHalfReason(total, fh));
            distributions.put(StatMetric.SecondHalfGoals, new ScoreMatrix(sh * homeShare, sh * (1 - homeShare), rho).total());
        }

        Double corners = lambdas.get(StatMetric.Corners);
        if (corners != null) {
            distributions.put(StatMetric.Corners, CountDistribution.negativeBinomial(corners, options.cornersDispersion()));
        }

        Double yellow = lambdas.get(StatMetric.YellowCards);
        if (yellow != null) {
            distributions.put(StatMetric.YellowCards, CountDistribution.negativeBinomial(yellow, options.yellowCardsDispersion()));
        }

        Double red = lambdas.get(StatMetric.RedCards);
        if (red != null) {
            distributions.put(StatMetric.RedCards, CountDistribution.poisson(red));
        }

        Double penalties = lambdas.get(StatMetric.Penalties);
        if (penalties != null) {
            distributions.put(StatMetric.Penalties, CountDistribution.poisson(penalties));
        }

        int[] resultPercents = PoissonMath.toPercents(result);
        int[] firstHalfPercents = firstHalf == null ? null : PoissonMath.toPercents(firstHalf);
        CountDistribution penaltyDistribution = distributions.get(StatMetric.Penalties);
        OutcomeProbabilities outcomes = new OutcomeProbabilities(
            resultPercents[0], resultPercents[1], resultPercents[2],
            PoissonMath.toPercent(bothTeamsScore),
            firstHalfPercents == null ? null : firstHalfPercents[0],
            firstHalfPercents == null ? null : firstHalfPercents[1],
            firstHalfPercents == null ? null : firstHalfPercents[2],
            penaltyDistribution == null ? null : PoissonMath.toPercent(penaltyDistribution.over(new BigDecimal("0.5"))),
            likelyScores(scores),
            likelyFirstHalf);

        List<StatProjection> stats = DEFS.stream()
            .filter(def -> lambdas.containsKey(def.metric()))
            .map(def -> toStat(def, lambdas.get(def.metric()), distributions.get(def.metric()), reasons.get(def.metric())))
            .toList();

        return new MatchProjection(lambdas, reasons, result, bothTeamsScore, firstHalf, outcomes, stats, distributions);
    }

    /**
     * Gerekçeleri her dil için ayrı birleştirir: boşlar atlanır, tekrar edenler bir kez yazılır.
     *
     * @param parts Gerekçeler
     * @return Birleşik gerekçe
     */
    public static LocalizedText join(LocalizedText... parts) {
        return new LocalizedText(
            joinText(Arrays.stream(parts).map(LocalizedText::tr).toList()),
            joinText(Arrays.stream(parts).map(LocalizedText::en).toList()));
    }

    private static String joinText(List<String> parts) {
        return parts.stream()
            .filter(Objects::nonNull)
            .filter(part -> !part.isBlank())
            .distinct()
            .collect(Collectors.joining(" "));
    }

    private static void take(Map<StatMetric, Double> lambdas, Map<StatMetric, LocalizedText> reasons, StatMetric metric, AiMetric value, double max) {
        Double expected = value == null ? null : value.expected();
        if (expected == null || expected.isNaN() || expected.isInfinite()) {
            log.warn("AI response has no valid expected value for {}; metric skipped.", metric);

            return;
        }

        lambdas.put(metric, round2(Math.max(0, Math.min(max, expected))));
        reasons.put(metric, LocalizedText.of(value.reasoning(), value.reasoningEn()));
    }

    private static List<ScoreChance> likelyScores(ScoreMatrix matrix) {
        return matrix.likely(LIKELY_SCORE_COUNT).stream()
            .map(cell -> new ScoreChance(cell.home(), cell.away(), PoissonMath.toPercent(cell.probability())))
            .toList();
    }

    private static StatProjection toStat(MetricDef def, double lambda, CountDistribution distribution, LocalizedText reasoning) {
        List<LineProbability> lines = def.lines().stream()
            .map(line -> {
                int over = PoissonMath.toPercent(distribution.over(line));

                return new LineProbability(line, over, 100 - over);
            })
            .toList();

        return new StatProjection(def.metric(), def.label(), BigDecimal.valueOf(round2(lambda)), distribution.quantile(0.10),
            distribution.quantile(0.90), lines, reasoning);
    }

    private static LocalizedText secondHalfReason(double total, double firstHalf) {
        DecimalFormat tr = new DecimalFormat("0.0#", DecimalFormatSymbols.getInstance(Locale.forLanguageTag("tr-TR")));
        DecimalFormat en = new DecimalFormat("0.0#", DecimalFormatSymbols.getInstance(Locale.ROOT));

        return new LocalizedText(
            "Toplam gol beklentisinden (" + tr.format(total) + ") ilk yarı beklentisi (" + tr.format(firstHalf) + ") çıkarılarak hesaplandı.",
            "Total goal expectation (" + en.format(total) + ") minus the first-half expectation (" + en.format(firstHalf) + ").");
    }

    // V1'deki Math.Round(x, 2) gibi: double'ın tam değeri üzerinden, yarım değerde çifte yuvarlar.
    static double round2(double value) {
        return new BigDecimal(value).setScale(2, RoundingMode.HALF_EVEN).doubleValue();
    }

    private static List<BigDecimal> lines(String... values) {
        return Arrays.stream(values).map(BigDecimal::new).toList();
    }
}