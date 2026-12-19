package com.matchforecast.backendv2.forecasts.engine;

import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.options;
import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.sample;
import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import java.math.BigDecimal;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.OutcomeProbabilities;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.StatMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.StatProjection;
import org.junit.jupiter.api.Test;

/**
 * Model çıktısının doğrulanması ve olasılıklara çevrilmesi; beklenen değerler v1 testleriyle aynı.
 */
class ProjectionBuilderTest {

    private static StatProjection stat(MatchProjection projection, StatMetric metric) {
        return projection.stats().stream().filter(s -> s.metric() == metric).findFirst().orElseThrow();
    }

    private static int over(StatProjection stat, String line) {
        return stat.lines().stream().filter(l -> l.line().compareTo(new BigDecimal(line)) == 0).findFirst().orElseThrow().over();
    }

    @Test
    void missingGoalExpectationThrows() {
        assertThatThrownBy(() -> ProjectionBuilder.build(sample(null, 1.0, 1.1, 10.2, 4.6, 0.2, null), options()))
            .isInstanceOf(ForecastException.class);
    }

    @Test
    void missingOptionalMetricIsSkipped() {
        MatchProjection projection = ProjectionBuilder.build(sample(1.6, 1.0, 1.1, null, 4.6, 0.2, null), options());

        assertThat(projection.stats()).noneMatch(s -> s.metric() == StatMetric.Corners);
        assertThat(projection.stats()).anyMatch(s -> s.metric() == StatMetric.TotalGoals);
    }

    @Test
    void invalidValuesAreClamped() {
        MatchProjection projection = ProjectionBuilder.build(sample(1.6, -1.0, 3.5, 40.0, 4.6, 0.2, null), options());

        assertThat(projection.lambdas().get(StatMetric.AwayGoals)).isZero();
        assertThat(projection.lambdas().get(StatMetric.Corners)).isEqualTo(20);
        // İlk yarı golü toplam gol beklentisini (1.6 + 0) geçemez.
        assertThat(projection.lambdas().get(StatMetric.FirstHalfGoals)).isEqualTo(1.6);
    }

    @Test
    void totalGoalsAndPercentagesAreConsistent() {
        MatchProjection projection = ProjectionBuilder.build(sample(), options());

        StatProjection total = stat(projection, StatMetric.TotalGoals);
        assertThat(total.expected()).isEqualByComparingTo("2.6");
        assertThat(total.rangeMin()).isEqualTo(1);
        assertThat(total.rangeMax()).isEqualTo(5);
        assertThat(total.lines()).allMatch(l -> l.over() + l.under() == 100);

        OutcomeProbabilities outcomes = projection.outcomes();
        assertThat(outcomes.home() + outcomes.draw() + outcomes.away()).isEqualTo(100);
        assertThat(outcomes.firstHalfHome() + outcomes.firstHalfDraw() + outcomes.firstHalfAway()).isEqualTo(100);
        assertThat(outcomes.likelyScores()).hasSize(3);
        assertThat(outcomes.penaltyYes()).isNull();
    }

    @Test
    void secondHalfIsTotalMinusFirstHalf() {
        MatchProjection projection = ProjectionBuilder.build(sample(), options());

        assertThat(projection.lambdas().get(StatMetric.SecondHalfGoals)).isEqualTo(1.5);
        StatProjection secondHalf = stat(projection, StatMetric.SecondHalfGoals);
        assertThat(over(secondHalf, "0.5")).isEqualTo(76);
        assertThat(secondHalf.reasoning().tr()).isEqualTo("Toplam gol beklentisinden (2,6) ilk yarı beklentisi (1,1) çıkarılarak hesaplandı.");
        assertThat(secondHalf.reasoning().en()).isEqualTo("Total goal expectation (2.6) minus the first-half expectation (1.1).");

        MatchProjection withoutFirstHalf = ProjectionBuilder.build(sample(1.6, 1.0, null, 10.2, 4.6, 0.2, null), options());
        assertThat(withoutFirstHalf.stats()).noneMatch(s -> s.metric() == StatMetric.SecondHalfGoals);
        assertThat(withoutFirstHalf.outcomes().firstHalfHome()).isNull();
    }

    @Test
    void penaltiesGiveYesProbability() {
        MatchProjection projection = ProjectionBuilder.build(sample(1.6, 1.0, 1.1, 10.2, 4.6, 0.2, 0.3), options());

        // P(en az bir penaltı) = 1 − e^−0,3 ≈ %26
        assertThat(projection.outcomes().penaltyYes()).isEqualTo(26);
        assertThat(over(stat(projection, StatMetric.Penalties), "0.5")).isEqualTo(26);
    }

    @Test
    void cornersHaveNoLinesAndNegativeBinomialWidensRange() {
        StatProjection corners = stat(ProjectionBuilder.build(sample(), options()), StatMetric.Corners);

        assertThat(corners.lines()).isEmpty();
        assertThat(corners.expected()).isEqualByComparingTo("10.2");
        assertThat(corners.rangeMin()).isEqualTo(6);
        assertThat(corners.rangeMax()).isEqualTo(15);
    }

    @Test
    void configuredModelsChangeProbabilities() {
        ForecastProperties plain = new ForecastProperties(5, 55, 92, 51, 52, 0, 0, 0, true, 0.5, 5, 4, 20, 10, 1.5, 1.5);
        MatchProjection plainProjection = ProjectionBuilder.build(sample(), plain);
        MatchProjection tuned = ProjectionBuilder.build(sample(), options());

        assertThat(tuned.result().draw()).isGreaterThan(plainProjection.result().draw());
        // Sarı kart 3.5 Üst: Poisson %67, negatif binom %65.
        assertThat(over(stat(plainProjection, StatMetric.YellowCards), "3.5")).isEqualTo(67);
        assertThat(over(stat(tuned, StatMetric.YellowCards), "3.5")).isEqualTo(65);
    }

    @Test
    void englishFallsBackToTurkishReasoning() {
        MatchProjection projection = ProjectionBuilder.build(sample(), options());

        assertThat(projection.reasons().get(StatMetric.FirstHalfGoals).en()).isEqualTo("İlk yarı temkinli.");
        assertThat(projection.reasons().get(StatMetric.TotalGoals).tr()).isEqualTo("Ev sahibi içeride etkili. Deplasman hücumu zayıf.");
    }
}