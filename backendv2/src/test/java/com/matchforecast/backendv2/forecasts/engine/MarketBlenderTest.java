package com.matchforecast.backendv2.forecasts.engine;

import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.options;
import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.sample;
import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.ThreeWay;
import com.matchforecast.backendv2.models.common.forecast.MarketComparison;
import com.matchforecast.backendv2.models.common.forecast.MarketLine;
import com.matchforecast.backendv2.models.common.match.MarketOdds;
import com.matchforecast.backendv2.models.common.match.MarketPrice;
import org.junit.jupiter.api.Test;

/**
 * Model–piyasa karşılaştırması ve ilk yarı harmanı.
 */
class MarketBlenderTest {

    private final MatchProjection projection = ProjectionBuilder.build(sample(), options());

    @Test
    void compareBlendsWithWeight() {
        MarketOdds odds = new MarketOdds(5, new MarketPrice(0.40, 2.4), new MarketPrice(0.30, 3.2), new MarketPrice(0.30, 3.2),
            new MarketPrice(0.55, 1.75), null, null, null, null, null, null, null);

        MarketComparison result = MarketBlender.compare(projection, odds, 0.5);

        assertThat(result.bookmakers()).isEqualTo(5);
        assertThat(result.marketWeightPercent()).isEqualTo(50);
        MarketLine home = result.lines().stream().filter(l -> l.key().equals("home")).findFirst().orElseThrow();
        assertThat(home.market()).isEqualTo(40);
        assertThat(home.blended()).isBetween((home.model() + 40) / 2 - 1, (home.model() + 40) / 2 + 1);
        assertThat(result.lines()).anyMatch(l -> l.key().equals("over25")).noneMatch(l -> l.key().equals("bttsYes"));
    }

    @Test
    void compareWithoutOddsIsNull() {
        assertThat(MarketBlender.compare(projection, null, 0.5)).isNull();
        assertThat(MarketBlender.compare(projection, MarketOdds.EMPTY, 0.5)).isNull();
    }

    @Test
    void blendFirstHalfMixesWithMarket() {
        MarketOdds odds = new MarketOdds(5, null, null, null, null, null,
            new MarketPrice(0.30, 3.3), new MarketPrice(0.45, 2.2), new MarketPrice(0.25, 4.0), null, null, null);
        ThreeWay model = projection.firstHalf();

        MatchProjection blended = MarketBlender.blendFirstHalf(projection, odds, 0.5);

        assertThat(blended.firstHalf().home()).isCloseTo((model.home() + 0.30) / 2, within(1e-6));
        assertThat(blended.firstHalf().draw()).isCloseTo((model.draw() + 0.45) / 2, within(1e-6));
        assertThat(blended.outcomes().firstHalfHome() + blended.outcomes().firstHalfDraw() + blended.outcomes().firstHalfAway()).isEqualTo(100);
        assertThat(blended.distributions()).isSameAs(projection.distributions());
        assertThat(MarketBlender.blendFirstHalf(projection, MarketOdds.EMPTY, 0.5)).isSameAs(projection);
    }
}