package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.math.BigDecimal;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.models.common.match.MarketOdds;
import com.matchforecast.backendv2.models.common.match.MarketPrice;
import org.junit.jupiter.api.Test;

/**
 * Gol beklentisinin piyasayla karıştırılması (v1'deki SeasonRatingsTests ile aynı örnek).
 */
class MarketGoalsTest {

    @Test
    void movesTowardsMarketAndRecoversMarketGoals() {
        ScoreMatrix scores = new ScoreMatrix(2.1, 0.8, -0.1);
        MarketOdds odds = new MarketOdds(5, new MarketPrice(scores.outcome().home(), 0), new MarketPrice(scores.outcome().draw(), 0),
            new MarketPrice(scores.outcome().away(), 0), new MarketPrice(scores.total().over(new BigDecimal("2.5")), 0), null, null, null, null, null, null, null);

        MarketBlender.Goals market = MarketBlender.marketGoals(odds, -0.1);
        assertThat(market.home()).isCloseTo(2.1, within(0.05));
        assertThat(market.away()).isCloseTo(0.8, within(0.05));

        AiStatsResponse ai = new AiStatsResponse("", "", new AiMetric(1.2, "a", null), new AiMetric(1.2, "b", null), new AiMetric(1.0, "c", null),
            null, null, null, null);
        AiStatsResponse blended = MarketBlender.blendGoals(ai, odds, 0.2, -0.1);
        assertThat(blended.homeGoals().expected()).isBetween(1.3, 1.4);
        assertThat(blended.awayGoals().expected()).isBetween(1.08, 1.15);
        assertThat(blended.homeGoals().reasoning()).isEqualTo("a");
        assertThat(MarketBlender.blendGoals(ai, odds, 0, -0.1)).isSameAs(ai);
        assertThat(MarketBlender.blendGoals(ai, null, 0.2, -0.1)).isSameAs(ai);
    }
}
