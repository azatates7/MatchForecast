package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.MarketComparison;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.MarketLine;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.OddsMove;
import org.junit.jupiter.api.Test;

/**
 * Maç öncesi yenilemede oran hareketi.
 */
class OddsMovementTest {

    private static final OffsetDateTime NIGHT = OffsetDateTime.parse("2026-12-20T00:10:00+03:00");

    private static MarketComparison market(double home, double draw) {
        return new MarketComparison(8, 50, List.of(new MarketLine("home", 50, 48, 49, home), new MarketLine("draw", 25, 27, 26, draw)), null);
    }

    @Test
    void onlyMeaningfulChangesAreRecorded() {
        MarketComparison moved = OddsMovement.apply(market(1.95, 3.41), market(2.10, 3.40), NIGHT);

        assertThat(moved.movement()).containsExactly(new OddsMove("home", 2.10, 1.95, NIGHT));
    }

    @Test
    void firstOddsAreKeptOnLaterRefreshes() {
        MarketComparison first = OddsMovement.apply(market(1.95, 3.40), market(2.10, 3.40), NIGHT);

        MarketComparison second = OddsMovement.apply(market(1.90, 3.40), first, NIGHT.plusHours(12));

        assertThat(second.movement()).containsExactly(new OddsMove("home", 2.10, 1.90, NIGHT));
    }

    @Test
    void unchangedOrMissingOddsLeaveComparisonAsIs() {
        MarketComparison current = market(2.10, 3.40);

        assertThat(OddsMovement.apply(current, market(2.10, 3.40), NIGHT)).isSameAs(current);
        assertThat(OddsMovement.apply(current, null, NIGHT)).isSameAs(current);
        assertThat(OddsMovement.apply(null, current, NIGHT)).isNull();
    }
}
