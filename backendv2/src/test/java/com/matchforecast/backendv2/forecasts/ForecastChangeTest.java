package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.OutcomeProbabilities;
import com.matchforecast.backendv2.models.common.forecast.PreviousForecast;
import com.matchforecast.backendv2.models.common.forecast.ScoreChance;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.push.PushSender.PushMessage;
import org.junit.jupiter.api.Test;

/**
 * Maç öncesi yenilemede tahmin değişti mi (v1'deki ForecastChangeTests örnekleri).
 */
class ForecastChangeTest {

    private static final MatchSummary MATCH = new MatchSummary(7, OffsetDateTime.parse("2026-12-22T20:00:00+03:00"), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "NS", null, null, null, null, null, null, null, null, null, null, null, null, 203, 2026, null);

    private static OutcomeProbabilities outcomes(int home, int draw, int away, int homeGoals, int awayGoals) {
        return new OutcomeProbabilities(home, draw, away, 50, null, null, null, null, List.of(new ScoreChance(homeGoals, awayGoals, 10)), null);
    }

    private static ForecastResult forecast(OutcomeProbabilities before, OutcomeProbabilities after) {
        return new ForecastResult(MATCH, null, after, null, null, null, null, null, null, null, null, null, null,
            before == null ? null : new PreviousForecast(null, before), null, false, null);
    }

    @Test
    void changesWhenFavouriteOrScoreChangesNotWhenOnlyPercentMoves() {
        OutcomeProbabilities before = outcomes(52, 26, 22, 2, 1);

        assertThat(ForecastChange.changed(forecast(before, outcomes(48, 28, 24, 2, 1)))).isFalse();
        assertThat(ForecastChange.changed(forecast(before, outcomes(48, 28, 24, 1, 0)))).isTrue();
        assertThat(ForecastChange.changed(forecast(before, outcomes(30, 36, 34, 1, 1)))).isTrue();
        assertThat(ForecastChange.changed(forecast(null, outcomes(30, 36, 34, 1, 1)))).isFalse();
    }

    @Test
    void messageDescribesTheChangeInUsersLanguage() {
        ForecastResult forecast = forecast(outcomes(52, 26, 22, 2, 1), outcomes(30, 36, 34, 1, 1));

        PushMessage turkish = ForecastChange.message(MATCH, forecast, "tr");
        assertThat(turkish.body()).isEqualTo("Galatasaray – Fenerbahçe: resmi 11'lerle tahmin değişti. Galatasaray kazanır 2-1 => Beraberlik 1-1.");
        assertThat(ForecastChange.message(MATCH, forecast, "en").body())
            .isEqualTo("Galatasaray – Fenerbahçe: forecast changed with the starting XIs. Galatasaray win 2-1 => Draw 1-1.");
        assertThat(turkish.url()).isEqualTo("/match/7");
        assertThat(turkish.tag()).isEqualTo("match-7-forecast");
    }
}
