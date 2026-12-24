package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.matches.MatchDetails.MatchXg;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.FormStreaks;
import com.matchforecast.backendv2.models.common.forecast.KeyPlayer;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Form satırının ek alanları: öne çıkan oyuncular, rotasyon, saha formu, seriler ve xG; örnekler v1 testlerinden.
 */
class KeyPlayersTest {

    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-30T19:00:00+03:00");
    private static final TeamForm EMPTY = new TeamForm("Sunderland", null, null, null, null, null, null, null, null, null, null, null, null, null, null,
        null, null);

    private static PlayerSeasonStats stats(int id, String name, int apps, int starts, int minutes, int goals, int assists, int tackles,
                                           int interceptions, int dribbles) {
        return new PlayerSeasonStats(id, name, apps, starts, minutes, goals, assists, null, tackles, interceptions, dribbles);
    }

    private static TeamRecentMatch match(int daysBefore, String result, boolean home, int scored, int conceded, Boolean league) {
        return new TeamRecentMatch(KICKOFF.minusDays(daysBefore), "Süper Lig", result, 100 + daysBefore, "Rakip", home, scored, conceded, null, null, league);
    }

    @Test
    void regularsAndScorersAreListedOnceWithRoles() {
        List<KeyPlayer> players = KeyPlayers.of(List.of(
            stats(1, "A. Şimşir", 16, 15, 1300, 6, 3, 0, 0, 0),
            stats(2, "Yedek Golcü", 10, 1, 300, 4, 0, 0, 0, 0),
            stats(3, "Kaleci", 16, 16, 1440, 0, 0, 0, 0, 0)));

        assertThat(players).extracting(KeyPlayer::playerId).containsExactly(3, 1, 2);
        assertThat(players.get(1).roles()).containsExactly(KeyPlayers.TOP_SCORER, KeyPlayers.TOP_ASSISTER);
        assertThat(players).allMatch(p -> p.teamMatches() == 16);
        assertThat(KeyPlayers.of(List.of())).isNull();
    }

    @Test
    void categoryLeadersAreAddedEvenWhenTheyDoNotStart() {
        List<PlayerSeasonStats> squad = new ArrayList<>(IntStream.rangeClosed(1, 11).mapToObj(i -> stats(i, "P" + i, 16, 16, 1440, 0, 0, 0, 0, 0)).toList());
        squad.add(stats(50, "Yedek Kesici", 8, 0, 200, 0, 0, 3, 9, 0));
        squad.add(stats(51, "Yedek Çalımcı", 6, 0, 150, 0, 0, 12, 0, 7));

        List<KeyPlayer> players = KeyPlayers.of(squad);

        assertThat(players).filteredOn(p -> p.playerId() == 50).singleElement().satisfies(p -> assertThat(p.roles()).containsExactly(KeyPlayers.TOP_INTERCEPTOR));
        assertThat(players).filteredOn(p -> p.playerId() == 51).singleElement()
            .satisfies(p -> assertThat(p.roles()).containsExactly(KeyPlayers.TOP_TACKLER, KeyPlayers.TOP_DRIBBLER));
        // Kimse gol atmadı: golcü lideri yok.
        assertThat(players).noneMatch(p -> p.roles() != null && p.roles().contains(KeyPlayers.TOP_SCORER));
    }

    @Test
    void restedRegularsSkipAbsentPlayersAndNeedOfficialLineup() {
        // 1..8 düzenli (14 maçın en az yarısında), 9 ve 10 az başlamış.
        TeamForm form = EMPTY.withKeyPlayers(IntStream.rangeClosed(1, 10)
            .mapToObj(i -> new KeyPlayer(i, "Oyuncu " + i, i <= 8 ? 15 - i : 3, 14, 0, 0, null, null)).toList());
        TeamLineup lineup = lineup(TeamLineup.OFFICIAL, IntStream.of(1, 2, 9, 10, 21, 22, 23, 24, 25, 26, 27));
        TeamAbsence injured = new TeamAbsence("Sunderland", "Oyuncu 5", TeamAbsence.INJURED, null, 5, null, null, null);

        assertThat(KeyPlayers.rested(form, lineup, TeamLineup.OFFICIAL, List.of(injured))).containsExactly("Oyuncu 3", "Oyuncu 4", "Oyuncu 6", "Oyuncu 7", "Oyuncu 8");
        assertThat(KeyPlayers.rested(form, lineup(TeamLineup.PROBABLE, IntStream.rangeClosed(1, 11)), TeamLineup.OFFICIAL, List.of())).isNull();
        assertThat(KeyPlayers.rested(form, lineup(TeamLineup.PROBABLE, IntStream.rangeClosed(1, 11)), TeamLineup.PROBABLE, List.of())).isEmpty();
        assertThat(KeyPlayers.rested(EMPTY, lineup, TeamLineup.OFFICIAL, List.of())).isNull();
        assertThat(KeyPlayers.rested(form, lineup(TeamLineup.OFFICIAL, IntStream.rangeClosed(1, 11)), TeamLineup.OFFICIAL, List.of())).isEmpty();
    }

    private static TeamLineup lineup(String kind, IntStream ids) {
        return new TeamLineup("Sunderland", "4-3-3", ids.mapToObj(id -> new LineupPlayer("P" + id, null, null, id, null)).toList(), kind, null);
    }

    @Test
    void streaksCountBackFromTheLatestMatchBeforeThisOne() {
        // İlk satır bu maçın kendisi: sayılmaz.
        TeamForm form = TeamForms.withStreaks(EMPTY, true, List.of(match(0, "L", true, 0, 1, true), match(4, "W", true, 3, 0, true),
            match(8, "W", false, 1, 0, true), match(12, "D", true, 2, 2, true), match(16, "L", false, 0, 1, true)), KICKOFF);

        assertThat(form.streaks()).isEqualTo(new FormStreaks(2, 3, 3, 2, 0, 0));
        assertThat(form.venueForm()).isEqualTo("WD");
    }

    @Test
    void venueFormCountsOnlyLeagueMatches() {
        TeamForm form = TeamForms.withStreaks(EMPTY, true, List.of(match(2, "W", true, 1, 0, false), match(6, "D", true, 1, 0, true),
            match(10, "W", true, 1, 0, null), match(14, "L", true, 1, 0, true)), KICKOFF);

        assertThat(form.venueForm()).isEqualTo("DL");
        assertThat(form.streaks().unbeaten()).isEqualTo(3);
    }

    @Test
    void recentXgAveragesTheLastFiveMatchesWithData() {
        List<TeamRecentMatch> recent = IntStream.rangeClosed(1, 6).mapToObj(day -> match(day, "W", true, 1, 0, true)).toList();
        // En eski maç (6 gün önce) pencereye girmez; takım bazen ev sahibi bazen deplasman.
        Map<Integer, MatchXg> xg = Map.of(101, new MatchXg(7, 2.0, 9, 1.0), 102, new MatchXg(9, 1.0, 7, 1.0), 103, new MatchXg(7, 1.5, 9, 0.5),
            104, new MatchXg(7, null, 9, 0.5), 106, new MatchXg(7, 9.0, 9, 9.0));

        assertThat(RecentXg.average(7, KICKOFF, recent, xg::get)).isEqualTo(new RecentXg.Result(1.5, 0.83, 3));
        assertThat(RecentXg.average(7, KICKOFF, recent.subList(0, 2), xg::get)).isNull();
    }

    @Test
    void formSurvivesJsonRoundTripWithV1Names() {
        JsonMapper json = JsonMapper.builder().build();
        TeamForm form = EMPTY.withKeyPlayers(List.of(new KeyPlayer(1, "A", 5, 9, 1, 2, 7.1, List.of(KeyPlayers.TOP_SCORER))))
            .withStreaks("WD", new FormStreaks(1, 2, 3, 4, 5, 6)).withRestedRegulars(List.of("B")).withRecentXg(1.6, 1.0, 5);

        String text = json.writeValueAsString(form);

        assertThat(json.readValue(text, TeamForm.class)).isEqualTo(form);
        assertThat(text).contains("\"venueForm\":\"WD\"", "\"cleanSheets\":4", "\"teamMatches\":9", "\"restedRegulars\":[\"B\"]", "\"xgFor\":1.6",
            "\"xgAgainst\":1.0", "\"xgMatches\":5");
    }
}
