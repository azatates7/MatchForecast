package com.matchforecast.backendv2.forecasts.engine;

import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.options;
import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.sample;
import static org.assertj.core.api.Assertions.assertThat;

import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.Prediction;
import org.junit.jupiter.api.Test;

/**
 * Tahmin listesinin seçimi; örnek maçta v1 ile birebir aynı liste çıkmalı.
 */
class PredictionSelectorTest {

    private static List<Prediction> select(int count, int minPick, int maxPick) {
        return PredictionSelector.select(ProjectionBuilder.build(sample(), options()), options(count, minPick, maxPick), null);
    }

    @Test
    void sampleMatchGivesSamePicksAsV1() {
        List<Prediction> picks = PredictionSelector.select(ProjectionBuilder.build(sample(), options()), options(), null);

        assertThat(picks).extracting(p -> p.label().tr()).containsExactly("Ev 0.5 Üst", "ÇŞ 1X", "2Y 0.5 Üst", "1.5 Üst", "Dep 1.5 Alt");
        assertThat(picks).extracting(Prediction::confidence).containsExactly(80, 78, 76, 74, 74);
        assertThat(picks).extracting(Prediction::rank).containsExactly(1, 2, 3, 4, 5);
        assertThat(picks.get(1).reasoning().tr()).isEqualTo("Ev sahibi içeride etkili. Deplasman hücumu zayıf.");
        assertThat(picks.get(1).market()).isEqualTo("Double Chance");
        assertThat(picks.get(1).selection()).isEqualTo("Home/Draw");
    }

    @Test
    void atMostOnePerGroup() {
        List<Prediction> picks = select(30, 0, 100);

        List<String> groups = picks.stream()
            .map(p -> ForecastCatalog.OPTIONS.stream()
                .filter(o -> o.market().equals(p.market()) && o.selection().equals(p.selection()))
                .findFirst().orElseThrow().group())
            .toList();
        assertThat(groups).doesNotHaveDuplicates();
    }

    @Test
    void fillsOutsideBandButNeverAtFiftyOrBelow() {
        assertThat(select(5, 99, 100)).hasSize(5).first().extracting(p -> p.label().tr()).isEqualTo("Ev 0.5 Üst");

        List<Prediction> many = select(20, 99, 100);
        assertThat(many).isNotEmpty().allMatch(p -> p.confidence() > 50).hasSizeLessThan(20);
    }

    @Test
    void firstHalfGoalIsSeparateFromFirstHalfLines() {
        List<Prediction> picks = select(30, 0, 100);

        Prediction goal = picks.stream().filter(p -> p.label().tr().equals("İY gol olur")).findFirst().orElseThrow();
        assertThat(goal.market()).isEqualTo("Goals Over/Under First Half");
        assertThat(goal.selection()).isEqualTo("Over 0.5");
        assertThat(goal.label().en()).isEqualTo("HT goal: Yes");
        assertThat(picks).anyMatch(p -> p.label().tr().equals("İY 1.5 Alt"));
        assertThat(picks).noneMatch(p -> p.market().contains("Corner") || p.market().contains("Red") || p.market().contains("Penalt"));
    }

    @Test
    void bothTeamsScoreNeedsItsOwnMinimum() {
        for (double[] goals : new double[][] {{1.6, 1.0}, {1.5, 1.3}, {1.8, 1.4}, {1.2, 0.6}}) {
            List<Prediction> picks = PredictionSelector.select(
                ProjectionBuilder.build(sample(goals[0], goals[1], 1.0, 10.2, 4.6, 0.2, null), options()), options(30, 0, 100), null);

            assertThat(picks).filteredOn(p -> p.market().equals("Both Teams Score")).allMatch(p -> p.confidence() >= 52);
        }
    }
}