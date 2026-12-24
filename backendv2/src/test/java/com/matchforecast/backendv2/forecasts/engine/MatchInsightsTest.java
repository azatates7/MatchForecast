package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.tuple;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.matches.MatchDetails.MatchXg;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.CupRotation;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.ForecastRange;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.GoalTypes;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.OutcomePercents;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.PlayerImpact;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.ScorerChance;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.SetPieceStrength;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.TeamStakes;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import org.junit.jupiter.api.Test;

/**
 * Tahminin yanındaki ek bilgiler; beklenen sayılar v1'deki MatchInsightsTests ile aynıdır (SameNumbers testi iki sürümü birbirine bağlar).
 */
class MatchInsightsTest {

    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2027-05-09T20:00:00+03:00");

    private static MatchSummary match(String league, int leagueId, String round) {
        return new MatchSummary(1, KICKOFF, league, "Turkey", "Ev", "Dep", "NS", null, null, null, null, null, 1, 2, null, null, null, null, null, leagueId,
            2026, round);
    }

    private static PlayerSeasonStats player(int id, int goals, int assists, int penalties) {
        return new PlayerSeasonStats(id, "Oyuncu " + id, 30, 30, 2700, goals, assists, null, 0, 0, 0, penalties, penalties == 0 ? 0 : 1);
    }

    private static InsightSide side(String team, int id, double goals, List<TeamRecentMatch> recent, List<TeamNextMatch> next, Integer rested,
                                    PlayerSeasonStats... players) {
        return new InsightSide(team, id, goals, List.of(players), null, recent, next, rested, null);
    }

    private static TeamAbsence absence(String team, int id, String status) {
        return new TeamAbsence(team, "Oyuncu " + id, status, null, id, null, null, null);
    }

    private static TeamRecentMatch recent(int daysAgo, int league, int fixture) {
        return new TeamRecentMatch(KICKOFF.minusDays(daysAgo), "Lig", "W", fixture, null, true, null, null, null, null, true, league, 2026);
    }

    @Test
    void sameNumbersAsV1() {
        InsightSide home = side("Ev", 1, 2.4, List.of(), List.of(), null, player(10, 20, 2, 0), player(11, 9, 6, 0), player(12, 5, 1, 0));
        InsightSide away = side("Dep", 2, 0.8, List.of(), List.of(), null, player(20, 12, 0, 0), player(21, 4, 3, 0));
        List<TeamAbsence> absences = List.of(absence("Ev", 11, TeamAbsence.DOUBTFUL), absence("Dep", 20, TeamAbsence.INJURED));

        assertThat(ScorerChances.top(home, away, absences)).extracting(ScorerChance::playerId, ScorerChance::probability, ScorerChance::doubtful)
            .containsExactly(tuple(10, 73, false), tuple(21, 50, false), tuple(12, 35, false), tuple(11, 29, true));

        List<PlayerImpact> impacts = PlayerImpacts.of(home, away, absences, 0.2, -0.1);
        assertThat(impacts).extracting(PlayerImpact::playerId, PlayerImpact::contributionShare, PlayerImpact::doubtful)
            .containsExactly(tuple(11, 35, true), tuple(21, 37, false));
        assertThat(impacts.get(0).with()).isEqualTo(new OutcomePercents(72, 18, 10));

        ForecastRange range = ForecastRanges.of(1.6, 1.1, -0.1, null, false);
        assertThat(range.reasons()).containsExactly(ForecastRanges.NO_OFFICIAL_LINEUP, ForecastRanges.NO_SEASON_DATA);
        assertThat(range.low()).isEqualTo(new OutcomePercents(33, 22, 14));
        assertThat(range.high()).isEqualTo(new OutcomePercents(64, 31, 39));
    }

    // 18 takım, bir maç kaldı: lider şampiyon, son sıradaki küme düştü.
    @Test
    void readsTheTable() {
        List<StandingRow> rows = new ArrayList<>();
        for (int rank = 1; rank <= 18; rank++) {
            int id = rank == 1 ? 1 : rank == 18 ? 2 : 100 + rank;
            int points = rank == 1 ? 80 : rank <= 4 ? 70 - rank : rank <= 15 ? 50 - rank : 28 - rank;
            String zone = rank <= 4 ? "Promotion - Champions League" : rank >= 16 ? "Relegation" : null;
            rows.add(new StandingRow(rank, id, "T" + id, null, 33, 0, 0, 0, 0, 0, 0, points, null, zone, null, null, null, null, null, null));
        }

        LeagueStandings table = new LeagueStandings("Süper Lig", null, rows, false);
        List<TeamStakes> stakes = SeasonStakes.of(match("Süper Lig", 203, "Regular Season - 34"), table);

        assertThat(stakes).containsExactly(
            new TeamStakes("Ev", SeasonStakes.CHAMPION, "Low", 1, 1, -12, SeasonStakes.EUROPE, true, 35, 68),
            new TeamStakes("Dep", SeasonStakes.RELEGATED, "Low", 18, 1, 70, SeasonStakes.EUROPE, false, 56, -25));
        assertThat(SeasonStakes.concedeFactor(stakes, "Ev", 203)).isEqualTo(1.3);
        assertThat(SeasonStakes.concedeFactor(stakes, "Dep", 203)).isEqualTo(1);
        assertThat(SeasonStakes.concedeFactor(stakes, "Ev", 204)).isEqualTo(1);
        assertThat(SeasonStakes.of(match("Kupa", 206, "Quarter-finals"), table)).isEmpty();
    }

    // Lider 40, 2. 36, Avrupa bölgesinin sonu 30, dışındakiler 28, düşme hattı 10 puan.
    @Test
    void givesThePointGaps() {
        List<StandingRow> rows = new ArrayList<>();
        for (int rank = 1; rank <= 18; rank++) {
            int id = rank == 2 ? 1 : rank == 5 ? 2 : 100 + rank;
            int points = rank == 1 ? 40 : rank == 2 ? 36 : rank <= 4 ? 30 : rank <= 15 ? 28 : 10;
            String zone = rank <= 4 ? "Promotion - Champions League" : rank >= 16 ? "Relegation" : null;
            rows.add(new StandingRow(rank, id, "T" + id, null, 16, 0, 0, 0, 0, 0, 0, points, null, zone, null, null, null, null, null, null));
        }

        assertThat(SeasonStakes.of(match("Süper Lig", 203, "Regular Season - 17"), new LeagueStandings("Süper Lig", null, rows, false))).containsExactly(
            new TeamStakes("Ev", SeasonStakes.TITLE, "High", 2, 18, 4, SeasonStakes.EUROPE, true, 8, 26),
            new TeamStakes("Dep", SeasonStakes.TOP_PLACES, "Medium", 5, 18, 12, SeasonStakes.EUROPE, false, 2, 18));
    }

    @Test
    void listsCupRotationReasons() {
        MatchSummary cup = match("Türkiye Kupası", 206, "4th Round");
        InsightSide home = side("Ev", 1, 2, List.of(recent(5, 203, 0)), List.of(new TeamNextMatch(KICKOFF.plusDays(3), "UEFA Champions League", 5, null, null)),
            null);
        InsightSide away = side("Dep", 2, 1, List.of(recent(5, 205, 0)), List.of(), null);

        assertThat(CupRotations.of(cup, home, away, false)).containsExactly(
            new CupRotation("Ev", "High", List.of(CupRotations.LOWER_LEAGUE_OPPONENT, CupRotations.EUROPEAN_NEXT, CupRotations.EARLY_ROUND), null),
            new CupRotation("Dep", "Low", List.of(CupRotations.EARLY_ROUND), null));
        assertThat(CupRotations.of(cup, side("Ev", 1, 2, List.of(), List.of(), 2), away, false).get(0))
            .isEqualTo(new CupRotation("Ev", "Medium", List.of(CupRotations.OFFICIAL_LINEUP), 2));
        assertThat(CupRotations.of(match("Süper Lig", 203, "Regular Season - 34"), home, away, false)).isEmpty();
    }

    // Muhtemel 11'de as oyuncu eksikse seviye yükselir; ligi listede olmayan rakip alt ligden sayılır.
    @Test
    void probableLineupAndUnknownLeagueRaiseTheRotation() {
        MatchSummary cup = match("Türkiye Kupası", 206, "4th Round");
        InsightSide home = new InsightSide("Ev", 1, 2, List.of(), null, List.of(recent(5, 203, 0)), List.of(), null, 2);
        InsightSide away = side("Dep", 2, 1, List.of(recent(5, 9999, 0)), List.of(), null);

        assertThat(CupRotations.of(cup, home, away, false)).containsExactly(
            new CupRotation("Ev", "Medium", List.of(CupRotations.PROBABLE_LINEUP, CupRotations.LOWER_LEAGUE_OPPONENT, CupRotations.EARLY_ROUND), 2),
            new CupRotation("Dep", "Low", List.of(CupRotations.EARLY_ROUND), null));
        InsightSide many = new InsightSide("Ev", 1, 2, List.of(), null, List.of(), List.of(), null, 4);
        assertThat(CupRotations.of(cup, many, away, true).get(0).level()).isEqualTo("High");
    }

    @Test
    void averagesCorners() {
        InsightSide side = side("Ev", 1, 2, List.of(recent(3, 203, 31), recent(9, 203, 32), recent(15, 203, 33)), List.of(), null, player(10, 8, 0, 3));
        GoalTypes goals = new GoalTypes(15, 20, 5, 3);

        assertThat(SetPieces.of(side, KICKOFF, id -> id == 32 ? new MatchXg(7, null, 1, null, 2, 9) : new MatchXg(1, null, 7, null, 6, 4), goals))
            .isEqualTo(new SetPieceStrength("Ev", 7.0, 3.3, 3, 3, "High", 1, goals));
        assertThat(SetPieces.of(side, KICKOFF, id -> null, null)).isEqualTo(new SetPieceStrength("Ev", null, null, 0, 3, null, 1, null));
    }
}
