package com.matchforecast.backendv2.forecasts.engine;

import static com.matchforecast.backendv2.forecasts.engine.ForecastPromptTest.KICKOFF;
import static com.matchforecast.backendv2.forecasts.engine.ForecastPromptTest.match;
import static org.assertj.core.api.Assertions.assertThat;

import java.util.List;

import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.models.common.match.VenueRecord;
import org.junit.jupiter.api.Test;

/**
 * Form satırlarının API-Football verisinden oluşturulması; v1'deki RecentForm / StandingsForm kuralları.
 */
class TeamFormsTest {

    private static TeamRecentMatch played(int daysAgo, String result, String opponent, String competition) {
        return new TeamRecentMatch(KICKOFF.minusDays(daysAgo), competition, result, 100 + daysAgo, opponent, true, 2, 1, null, null);
    }

    private static StandingRow row(int rank, int teamId, String team, int points, String description, VenueRecord home, VenueRecord away) {
        return new StandingRow(rank, teamId, team, null, 15, 0, 0, 0, 0, 0, 0, points, null, description, null, null, null, null, home, away);
    }

    @Test
    void recentMatchesGiveLast5AndRest() {
        List<TeamRecentMatch> home = List.of(played(10, "L", "A", "Süper Lig"), played(3, "W", "B", "UEFA Europa League"),
            played(17, "D", "C", "Süper Lig"), played(24, "W", "D", "Süper Lig"), played(31, "W", "E", "Süper Lig"), played(38, "L", "F", "Süper Lig"));

        TeamForm form = TeamForms.build(match("Süper Lig", null), home, List.of(), null, List.of(), List.of(), null, null).get(0);

        assertThat(form.team()).isEqualTo("Galatasaray");
        assertThat(form.last5()).isEqualTo("WLDWW");
        assertThat(form.recent()).extracting(TeamRecentMatch::opponent).containsExactly("B", "A", "C", "D", "E");
        assertThat(form.lastMatchDate()).isEqualTo(KICKOFF.toLocalDate().minusDays(3));
        assertThat(form.lastMatchCompetition()).isEqualTo("UEFA Europa League");
    }

    @Test
    void standingsGiveVenueAveragesAndGoals() {
        LeagueStandings standings = new LeagueStandings("Süper Lig", null, List.of(
            row(1, 645, "Galatasaray", 38, "Promotion - Champions League", new VenueRecord(8, 18, 7), new VenueRecord(7, 10, 5)),
            row(2, 1, "Other", 30, null, null, null),
            row(16, 611, "Fenerbahce", 12, "Relegation - 1. Lig", new VenueRecord(7, 9, 10), new VenueRecord(8, 13, 20)),
            row(15, 2, "Safe", 14, null, null, null)), false);

        List<TeamForm> forms = TeamForms.build(match("Süper Lig", null), List.of(), List.of(), standings, List.of(), List.of(), null, null);

        TeamForm home = forms.get(0);
        assertThat(home.leaguePosition()).isEqualTo(1);
        assertThat(home.venueMatches()).isEqualTo(8);
        assertThat(home.venueGoalsFor()).isEqualTo(2.25);
        assertThat(home.venueGoalsAgainst()).isEqualTo(0.88);
        assertThat(home.pointsToLeader()).isZero();
        assertThat(home.relegationMargin()).isEqualTo(26);
        assertThat(home.zone()).isEqualTo("Promotion - Champions League");

        TeamForm away = forms.get(1);
        assertThat(away.venueGoalsFor()).isEqualTo(1.62);
        assertThat(away.pointsToLeader()).isEqualTo(26);
        assertThat(away.relegationMargin()).isEqualTo(-2);
        assertThat(away.zone()).isEqualTo("Relegation - 1. Lig");
    }

    @Test
    void firstLegOnlyInKnockoutRound() {
        TeamRecentMatch leg = new TeamRecentMatch(KICKOFF.minusDays(7), "UEFA Europa League", "L", 7, "Fenerbahce", false, 1, 2, null, null);

        TeamForm knockout = TeamForms.build(match("UEFA Europa League", "Round of 16"), List.of(leg), List.of(), null, List.of(), List.of(), null, null)
            .get(0);
        TeamForm league = TeamForms.build(match("UEFA Europa League", "League Stage - 8"), List.of(leg), List.of(), null, List.of(), List.of(), null,
            null).get(0);

        assertThat(knockout.previousMeeting()).isEqualTo(leg);
        assertThat(league.previousMeeting()).isNull();
    }

    @Test
    void nextMatchSkipsThisMatchAndSquadValueAloneOpensRow() {
        List<TeamNextMatch> next = List.of(new TeamNextMatch(KICKOFF, "Süper Lig", 1, "Fenerbahce", true),
            new TeamNextMatch(KICKOFF.plusDays(7), "Süper Lig", 3, "X", true), new TeamNextMatch(KICKOFF.plusDays(4), "Kupa", 2, "Y", false));

        List<TeamForm> forms = TeamForms.build(match("Süper Lig", null), List.of(played(3, "W", "B", "Süper Lig")), List.of(), null, next, List.of(),
            null, 250_000_000L);

        assertThat(forms).hasSize(2);
        assertThat(forms.get(0).nextMatch().fixtureId()).isEqualTo(2);
        assertThat(forms.get(1).team()).isEqualTo("Fenerbahce");
        assertThat(forms.get(1).squadValueEur()).isEqualTo(250_000_000L);
        assertThat(forms.get(1).last5()).isNull();
        assertThat(TeamForms.build(match("Süper Lig", null), List.of(), List.of(), null, next, next, null, null)).isEmpty();
    }

    @Test
    void researchedFormFillsGapsAndApiDataWins() {
        TeamForm researchedHome = new TeamForm("Galatasaray", "DDDDD", null, null, null, null, KICKOFF.toLocalDate().minusDays(5), "Kupa", null, null,
            null, null, null, null, null, null, null);
        TeamForm researchedAway = new TeamForm("Fenerbahce", "LDW", null, null, null, null, KICKOFF.toLocalDate().minusDays(4), "Süper Lig", null,
            null, null, null, null, null, null, null, null);
        // Ev sahibinin API'de yalnızca bu maç var (önceki maç yok): son 5 API'den, önceki maç tarihi araştırmadan.
        TeamRecentMatch sameMatch = new TeamRecentMatch(KICKOFF, "Süper Lig", "W", 1, "Fenerbahce", true, 1, 0, null, null);

        List<TeamForm> forms = TeamForms.build(match("Süper Lig", null), List.of(sameMatch), List.of(), null, List.of(), List.of(), null, null,
            List.of(researchedAway, researchedHome));

        assertThat(forms).extracting(TeamForm::team).containsExactly("Galatasaray", "Fenerbahce");
        assertThat(forms.get(0).last5()).isEqualTo("W");
        assertThat(forms.get(0).lastMatchDate()).isEqualTo(KICKOFF.toLocalDate().minusDays(5));
        assertThat(forms.get(0).lastMatchCompetition()).isEqualTo("Kupa");
        assertThat(forms.get(1)).isEqualTo(researchedAway);
    }
}