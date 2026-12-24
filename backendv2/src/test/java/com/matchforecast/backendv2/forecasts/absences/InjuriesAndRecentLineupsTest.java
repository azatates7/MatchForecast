package com.matchforecast.backendv2.forecasts.absences;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.matches.Squads.FixtureInjury;
import com.matchforecast.backendv2.matches.Squads;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * API-Football'un eksik listesi ve son maçlardan muhtemel 11 (v1'deki InjuriesAndRecentLineupsTests örnekleri).
 */
class InjuriesAndRecentLineupsTest {

    private static final String AMED = "Amed SK";
    private static final MatchSummary MATCH = new MatchSummary(1, OffsetDateTime.parse("2026-12-11T20:00:00+03:00"), "Süper Lig", "Turkey", "Çorum FK", AMED, "NS", null, null, null, null, null, 100, 200, null, null, null, null, null, 203, 2026, null);
    private static final LocalizedText YELLOW = LocalizedText.of("Sarı kart cezası", "Yellow card suspension");

    private static TeamAbsence absence(String player, String status, LocalizedText reason, Integer id) {
        return new TeamAbsence(AMED, player, status, reason, id, null, null, null);
    }

    private static TeamAbsence out(int id) {
        return absence("P" + id, TeamAbsence.INJURED, LocalizedText.of("Sakat", "Injured"), id);
    }

    private static LineupPlayer player(int id, String position) {
        return new LineupPlayer("P" + id, null, position, id, null);
    }

    private static TeamLineup xi(List<LineupPlayer> substitutes, int... ids) {
        List<LineupPlayer> players = new ArrayList<>();
        for (int i = 0; i < ids.length; i++) {
            players.add(player(ids[i], i == 0 ? "Goalkeeper" : i <= 4 ? "Defender" : i <= 8 ? "Midfielder" : "Attacker"));
        }

        return new TeamLineup(AMED, "4-4-2", players, TeamLineup.OFFICIAL, null, substitutes);
    }

    private static List<Integer> ids(List<LineupPlayer> players) {
        return players.stream().map(LineupPlayer::playerId).toList();
    }

    @Test
    void readsInjuriesWithoutDuplicates() {
        Squads.InjuriesResponse response = JsonMapper.builder().build().readValue("""
            { "errors": [], "response": [
              { "player": { "id": 10, "name": "D. Saba", "type": "Missing Fixture", "reason": "Yellow Cards" }, "team": { "id": 200 } },
              { "player": { "id": 10, "name": "D. Saba", "type": "Missing Fixture", "reason": "Yellow Cards" }, "team": { "id": 200 } },
              { "player": { "id": 12, "name": "E. Krasniqi", "type": "Questionable", "reason": "Knock" }, "team": { "id": 200 } },
              { "player": { "name": "" }, "team": { "id": 200 } } ] }
            """, Squads.InjuriesResponse.class);

        assertThat(Squads.injuries(response)).containsExactly(
            new FixtureInjury(200, 10, "D. Saba", FixtureInjury.MISSING, "Yellow Cards"),
            new FixtureInjury(200, 12, "E. Krasniqi", FixtureInjury.QUESTIONABLE, "Knock"));
    }

    @Test
    void mapsCardsToSuspendedAndEnrichesFromSquad() {
        List<TeamAbsence> absences = ApiFootballInjuries.toAbsences(List.of(
            new FixtureInjury(200, 10, "D. Saba", FixtureInjury.MISSING, "Yellow Cards"),
            new FixtureInjury(200, 12, "E. Krasniqi", FixtureInjury.MISSING, "Knee Injury"),
            new FixtureInjury(100, 30, "Umut", FixtureInjury.QUESTIONABLE, "Knock"),
            new FixtureInjury(999, 40, "Other", FixtureInjury.MISSING, "Red Card")), MATCH,
            Map.of(AMED, List.of(new LineupPlayer("Dia Saba", 14, "Attacker", 10, "saba.png"))));

        assertThat(absences).containsExactly(
            new TeamAbsence(AMED, "D. Saba", TeamAbsence.SUSPENDED, YELLOW, 10, "Attacker", 14, "saba.png"),
            absence("E. Krasniqi", TeamAbsence.INJURED, LocalizedText.of("Diz sakatlığı", "Knee Injury"), null),
            new TeamAbsence("Çorum FK", "Umut", TeamAbsence.DOUBTFUL, LocalizedText.of("Şüpheli", "Knock"), null, null, null, null));
    }

    @Test
    void mergeKeepsResearchedEntriesAndUpgradesToSuspended() {
        List<TeamAbsence> api = List.of(absence("D. Saba", TeamAbsence.SUSPENDED, YELLOW, 10), absence("Furkan Soyalp", TeamAbsence.SUSPENDED, YELLOW, 11),
            absence("A. Bülbül", TeamAbsence.INJURED, LocalizedText.of("Sakatlık", "Injury"), null));
        List<TeamAbsence> merged = ApiFootballInjuries.merge(List.of(
            absence("Dia Saba", TeamAbsence.DOUBTFUL, LocalizedText.of("Belirsiz", "Unclear"), 10),
            absence("Ali Turap Bülbül", TeamAbsence.INJURED, LocalizedText.of("Darbe", "Knock"), null)), api, false);

        assertThat(merged).extracting(TeamAbsence::player).containsExactly("Dia Saba", "Ali Turap Bülbül", "Furkan Soyalp");
        assertThat(merged.get(0).status()).isEqualTo(TeamAbsence.SUSPENDED);
        assertThat(merged.get(0).reason()).isEqualTo(YELLOW);
        assertThat(merged.get(1).reason().tr()).isEqualTo("Darbe");
        assertThat(ApiFootballInjuries.prompt(api)).contains("- Amed SK – D. Saba: Suspended (Sarı kart cezası)");
        assertThat(ApiFootballInjuries.prompt(List.of())).isEmpty();
    }

    @Test
    void replacesRuledOutPlayerWithMostFrequentStarterOfTheSamePosition() {
        List<TeamLineup> recent = List.of(xi(null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11), xi(null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 11),
            xi(null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 13));

        TeamLineup probable = RecentLineups.build(AMED, recent, List.of(out(10)));

        assertThat(probable.kind()).isEqualTo(TeamLineup.PROBABLE);
        assertThat(probable.formation()).isEqualTo("4-4-2");
        assertThat(ids(probable.players())).containsExactly(1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 11);
        assertThat(RecentLineups.build(AMED, recent, List.of(out(1)))).isNull();
        assertThat(RecentLineups.build(AMED, List.of(), List.of())).isNull();
        assertThat(RecentLineups.includesRuledOut(probable, List.of(out(12)))).isTrue();
        assertThat(RecentLineups.includesRuledOut(probable, List.of(out(10)))).isFalse();
    }

    @Test
    void benchTakesMostFrequentSquadPlayers() {
        List<TeamLineup> recent = List.of(
            xi(List.of(player(20, "Attacker"), player(21, "Defender"), player(22, "Goalkeeper")), 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11),
            xi(List.of(player(20, "Attacker"), player(23, "Midfielder")), 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 11),
            xi(List.of(player(21, "Defender"), player(24, "Midfielder")), 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 13));
        TeamLineup lineup = xi(null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 12, 11);

        assertThat(ids(RecentLineups.bench(lineup, recent, List.of(out(21))))).containsExactly(20, 10, 22);
        assertThat(RecentLineups.bench(lineup, List.of(xi(null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)), List.of())).isEmpty();
    }

    @Test
    void benchPrefersTheLatestSquad() {
        int[] starters = {1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11};
        List<LineupPlayer> older = List.of(player(20, "Defender"), player(21, "Midfielder"));
        List<TeamLineup> recent = Arrays.asList(xi(List.of(player(22, "Attacker"), player(20, "Defender")), starters), xi(older, starters), xi(older, starters));

        assertThat(ids(RecentLineups.bench(xi(null, starters), recent, List.of()))).containsExactly(20, 22);
    }
}
