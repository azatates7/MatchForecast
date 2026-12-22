package com.matchforecast.backendv2.forecasts.engine;

import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.options;
import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.sample;
import static org.assertj.core.api.Assertions.assertThat;

import java.util.List;
import java.util.Map;
import java.util.stream.IntStream;
import java.util.stream.Stream;

import com.matchforecast.backendv2.accuracy.AccuracyReport.SettledPick;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.Prediction;
import org.junit.jupiter.api.Test;

/**
 * Geçmiş isabetten olasılık düzeltmesi ve seçime etkisi.
 */
class ForecastCalibrationTest {

    private static final String GOALS = "Goals Over/Under";

    private static List<SettledPick> picks(String market, int confidence, int count, int hits) {
        return IntStream.range(0, count).mapToObj(i -> new SettledPick(market, confidence, i < hits)).toList();
    }

    @Test
    void shiftGrowsWithSamplesAndIsCapped() {
        // %74 denen 100 tahminin 82'si tuttu: fark 8 × 100 / 150 = 5,33 => 79.
        ForecastCalibration calibration = ForecastCalibration.build(
            Stream.concat(picks(GOALS, 74, 100, 82).stream(), picks("Match Winner", 65, 200, 190).stream()).toList(), options());

        assertThat(calibration.count()).isEqualTo(2);
        assertThat(calibration.apply(GOALS, 74)).isEqualTo(79);
        // Fark 30 puan ama düzeltme en fazla 6.
        assertThat(calibration.apply("Match Winner", 65)).isEqualTo(71);
        // Başka aralık ve başka tür düzeltilmez.
        assertThat(calibration.apply(GOALS, 64)).isEqualTo(64);
        assertThat(calibration.apply("Both Teams Score", 74)).isEqualTo(74);
    }

    @Test
    void smallSampleIsIgnoredAndResultStaysBetween1And99() {
        assertThat(ForecastCalibration.build(picks(GOALS, 74, 29, 29), options()).count()).isZero();
        assertThat(ForecastCalibration.build(picks(GOALS, 90, 500, 500), options()).apply(GOALS, 98)).isEqualTo(99);
        assertThat(ForecastCalibration.EMPTY.apply(GOALS, 74)).isEqualTo(74);
    }

    @Test
    void selectorShowsCalibratedPercentAndKeepsRaw() {
        MatchProjection projection = ProjectionBuilder.build(sample(), options());
        Prediction plain = PredictionSelector.select(projection, options(), null).get(0);
        int count = 400;
        ForecastCalibration calibration = ForecastCalibration.build(picks(plain.market(), plain.confidence(), count, 0), options());

        List<Prediction> calibrated = PredictionSelector.select(projection, options(30, 0, 100), calibration);

        assertThat(plain.rawConfidence()).isNull();
        assertThat(calibrated).allSatisfy(p -> assertThat(p.rawConfidence()).isNotNull());
        assertThat(calibrated).filteredOn(p -> p.market().equals(plain.market()) && p.rawConfidence().equals(plain.confidence()))
            .isNotEmpty().allSatisfy(p -> assertThat(p.confidence()).isEqualTo(p.rawConfidence() - 6));
    }

    @Test
    void groupMinimumHidesWeakOptionsOfThatGroup() {
        MatchProjection projection = ProjectionBuilder.build(sample(), options());
        String group = ForecastCatalog.BOTH_TEAMS_SCORE_GROUP;

        assertThat(PredictionSelector.select(projection, options(30, 0, 100), null)).anyMatch(p -> p.market().equals("Both Teams Score"));
        assertThat(PredictionSelector.select(projection, options(30, 0, 100, Map.of(group, 90), -0.1, 40, 20), null))
            .noneMatch(p -> p.market().equals("Both Teams Score"));
    }

    @Test
    void versionNamesTheAppliedSteps() {
        assertThat(ForecastVersions.of(false, false)).isEqualTo("v2");
        assertThat(ForecastVersions.of(true, true)).isEqualTo("v2+cal+base");
    }
}
