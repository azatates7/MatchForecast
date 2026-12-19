package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.math.BigDecimal;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.ThreeWay;
import org.junit.jupiter.api.Test;

/**
 * Dixon-Coles skor tablosu ve negatif binom; beklenen değerler v1 testlerindeki bağımsız (Python) hesaplarla aynı.
 */
class CountModelsTest {

    @Test
    void scoreMatrixWithoutCorrectionIsIndependentPoisson() {
        ThreeWay outcome = new ScoreMatrix(1.6, 1.0, 0).outcome();

        assertThat(outcome.home()).isCloseTo(0.5134, within(1e-4));
        assertThat(outcome.draw()).isCloseTo(0.2500, within(1e-4));
        assertThat(outcome.away()).isCloseTo(0.2366, within(1e-4));
        assertThat(new ScoreMatrix(1.0, 1.0, 0).bothTeamsScore()).isCloseTo(0.3996, within(1e-4));
    }

    @Test
    void dixonColesRaisesDrawAndMatchesReference() {
        ScoreMatrix matrix = new ScoreMatrix(1.6, 1.0, -0.1);
        ThreeWay outcome = matrix.outcome();

        assertThat(outcome.home()).isCloseTo(0.5016, within(1e-4));
        assertThat(outcome.draw()).isCloseTo(0.2738, within(1e-4));
        assertThat(outcome.away()).isCloseTo(0.2247, within(1e-4));
        assertThat(matrix.bothTeamsScore()).isCloseTo(0.5164, within(1e-4));
        assertThat(matrix.total().over(new BigDecimal("3.5"))).isCloseTo(0.2640, within(1e-4));
    }

    @Test
    void poissonQuantilesGiveEightyPercentRange() {
        assertThat(CountDistribution.poisson(2.5).over(new BigDecimal("2.5"))).isCloseTo(0.4562, within(1e-4));
        assertThat(CountDistribution.poisson(2.6).quantile(0.10)).isEqualTo(1);
        assertThat(CountDistribution.poisson(2.6).quantile(0.90)).isEqualTo(5);
        assertThat(CountDistribution.poisson(10.2).quantile(0.10)).isEqualTo(6);
        assertThat(CountDistribution.poisson(10.2).quantile(0.90)).isEqualTo(14);
        assertThat(CountDistribution.poisson(0).over(new BigDecimal("0.5"))).isZero();
        assertThat(CountDistribution.poisson(0).quantile(0.90)).isZero();
    }

    @Test
    void negativeBinomialWidensTails() {
        CountDistribution nb = CountDistribution.negativeBinomial(4.6, 20);

        assertThat(nb.over(new BigDecimal("3.5"))).isCloseTo(0.6474, within(1e-4));
        assertThat(nb.over(new BigDecimal("5.5"))).isCloseTo(0.3204, within(1e-4));
        assertThat(CountDistribution.negativeBinomial(10.2, 0).over(new BigDecimal("9.5")))
            .isCloseTo(CountDistribution.poisson(10.2).over(new BigDecimal("9.5")), within(1e-9));
    }

    @Test
    void percentsAlwaysSumToHundred() {
        int[] percents = PoissonMath.toPercents(new ThreeWay(0.333, 0.333, 0.334));

        assertThat(percents[0] + percents[1] + percents[2]).isEqualTo(100);
    }
}