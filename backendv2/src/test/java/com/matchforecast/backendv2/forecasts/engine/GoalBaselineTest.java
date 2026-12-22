package com.matchforecast.backendv2.forecasts.engine;

import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.options;
import static com.matchforecast.backendv2.forecasts.engine.EngineSamples.sample;
import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.VenueRecord;
import org.junit.jupiter.api.Test;

/**
 * Puan durumundan gol beklentisi ve modelin bu değere çekilmesi.
 */
class GoalBaselineTest {

    private static final MatchSummary MATCH = new MatchSummary(1, OffsetDateTime.parse("2026-12-20T19:00:00+03:00"), "Süper Lig", "Turkey",
        "Güçlü", "Zayıf", "NS", null, null, null, null, null, 1, 2, null, null, null, null, null, 203, 2026, "Regular Season - 17");

    private static StandingRow row(int rank, Integer id, String team, VenueRecord home, VenueRecord away) {
        return new StandingRow(rank, id, team, null, 20, 0, 0, 0, 0, 0, 0, 0, null, null, null, null, null, null, home, away);
    }

    // Lig ortalaması ev 1,5 / deplasman 1,0; güçlü takım iç sahada 2 kat atar, zayıf takım deplasmanda çok yer.
    private static LeagueStandings standings(int played) {
        return new LeagueStandings("Süper Lig", null, List.of(
            row(1, 1, "Güçlü", new VenueRecord(played, played * 2, played / 2), new VenueRecord(played, played, played)),
            row(2, 2, "Zayıf", new VenueRecord(played, played, played * 3 / 2), new VenueRecord(played, played / 2 * 2, played * 2))), false);
    }

    @Test
    void strongHomeTeamGetsMoreThanLeagueAverage() {
        GoalBaseline baseline = GoalBaseline.from(standings(10), MATCH, options());

        assertThat(baseline.leagueHome()).isEqualTo(1.5);
        assertThat(baseline.leagueAway()).isEqualTo(1.0);
        assertThat(baseline.leagueMatches()).isEqualTo(20);
        assertThat(baseline.home()).isGreaterThan(2);
        assertThat(baseline.away()).isLessThan(1);
    }

    @Test
    void missingOrTooSmallTableGivesNoBaseline() {
        assertThat(GoalBaseline.from(null, MATCH, options())).isNull();
        assertThat(GoalBaseline.from(standings(4), MATCH, options())).isNull();
        LeagueStandings withoutVenues = new LeagueStandings("Süper Lig", null, List.of(row(1, 1, "Güçlü", null, null), row(2, 2, "Zayıf", null, null)), false);
        assertThat(GoalBaseline.from(withoutVenues, MATCH, options())).isNull();
    }

    @Test
    void modelIsPulledIntoTheAllowedRangeAndFirstHalfScales() {
        GoalBaseline baseline = new GoalBaseline(2.0, 1.0, 1.5, 1.2, 100);

        AiStatsResponse anchored = baseline.anchor(sample(3.0, 1.1, 1.64, 10.0, 4.0, 0.2, null), 0.2, 0.25);

        assertThat(anchored.homeGoals().expected()).isEqualTo(2.4);
        assertThat(anchored.awayGoals().expected()).isEqualTo(1.1);
        // 1,64 × (2,4 + 1,1) / (3,0 + 1,1) = 1,4
        assertThat(anchored.firstHalfGoals().expected()).isEqualTo(1.4);
        assertThat(anchored.homeGoals().reasoning()).isEqualTo("Ev sahibi içeride etkili.");
        assertThat(anchored.corners().expected()).isEqualTo(10.0);
    }

    @Test
    void missingModelValueIsReplacedByBaseline() {
        AiStatsResponse anchored = new GoalBaseline(1.8, 0.9, 1.5, 1.2, 100)
            .anchor(new AiStatsResponse(null, null, null, new AiMetric(null, "Gerekçe", null), null, null, null, null, null), 0.2, 0.25);

        assertThat(anchored.homeGoals()).isEqualTo(new AiMetric(1.8, "Takımların sezon verisinden hesaplandı.",
            "Calculated from the teams' season data."));
        assertThat(anchored.awayGoals()).isEqualTo(new AiMetric(0.9, "Gerekçe", null));
    }
}
