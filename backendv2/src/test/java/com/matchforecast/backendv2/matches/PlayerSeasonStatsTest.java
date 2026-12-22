package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.List;

import com.matchforecast.backendv2.matches.MatchDetails.MatchXg;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Form satırının ek girdileri: oyuncu sezon istatistiği, maç xG'si, yedekler ve lig haftası; örnekler v1 testlerinden.
 */
class PlayerSeasonStatsTest {

    private static final JsonMapper JSON = JsonMapper.builder().build();

    @Test
    void sumsOnlyThisTeamsRowsWithWeightedRating() {
        PlayerRatings.SquadPlayersResponse response = JSON.readValue("""
            { "response": [ { "player": { "id": 9, "name": "A. Şimşir", "firstname": "Aykut Can" }, "statistics": [
                { "team": { "id": 998 }, "games": { "appearences": 10, "lineups": 9, "minutes": 800, "rating": "7.400000" }, "goals": { "total": 4, "assists": 2 },
                  "tackles": { "total": 14, "blocks": 2, "interceptions": 6 }, "dribbles": { "attempts": 20, "success": 11 } },
                { "team": { "id": 998 }, "games": { "appearences": 5, "lineups": 5, "minutes": 450, "rating": "7.100000" }, "goals": { "total": 2, "assists": null } },
                { "team": { "id": 111 }, "games": { "appearences": 7, "lineups": 7, "minutes": 600, "rating": "6.5" }, "goals": { "total": 9, "assists": 1 } } ] },
              { "player": { "id": 10, "name": "Hiç Oynamadı" }, "statistics": [ { "team": { "id": 998 }, "games": { "appearences": null } } ] } ] }
            """, PlayerRatings.SquadPlayersResponse.class);

        assertThat(PlayerSeasonStats.parse(response, 998)).containsExactly(new PlayerSeasonStats(9, "Aykut Şimşir", 15, 14, 1250, 6, 2, 7.3, 14, 6, 11));
    }

    @Test
    void matchXgKeepsMissingValuesNull() {
        MatchXg xg = MatchDetails.matchXg(JSON.readValue("""
            { "response": [ { "team": { "id": 645 }, "statistics": [ { "type": "expected_goals", "value": "1.84" } ] },
                            { "team": { "id": 611 }, "statistics": [ { "type": "expected_goals", "value": null } ] } ] }
            """, MatchDetails.StatisticsResponse.class));

        assertThat(xg).isEqualTo(new MatchXg(645, 1.84, 611, null));
        assertThat(MatchDetails.matchXg(JSON.readValue("{ \"response\": [] }", MatchDetails.StatisticsResponse.class))).isNull();
    }

    @Test
    void lineupKeepsSubstitutes() {
        String starters = String.join(",", java.util.stream.IntStream.rangeClosed(1, 11)
            .mapToObj(i -> "{\"player\":{\"id\":" + i + ",\"name\":\"P" + i + "\"}}").toList());
        String body = "{\"response\":[{\"team\":{\"name\":\"A\"},\"startXI\":[" + starters + "],\"substitutes\":[{\"player\":{\"id\":20,\"name\":\"Yedek\",\"pos\":\"G\"}}]},"
            + "{\"team\":{\"name\":\"B\"},\"startXI\":[" + starters + "],\"substitutes\":[]}]}";

        List<TeamLineup> lineups = MatchDataParsers.lineups(JSON.readValue(body, MatchDataParsers.LineupsResponse.class));

        assertThat(lineups.get(0).substitutes()).singleElement().satisfies(p -> assertThat(p.position()).isEqualTo("Goalkeeper"));
        assertThat(lineups.get(1).substitutes()).isNull();
        // Önbellek yazıp okuma: iki kurucu olsa da kayıt aynı okunur.
        assertThat(JSON.readValue(JSON.writeValueAsString(lineups.get(0)), TeamLineup.class)).isEqualTo(lineups.get(0));
    }

    @Test
    void leagueWeeksAreSeparatedFromCupAndEurope() {
        assertThat(List.of("Regular Season - 15", "Apertura - 5", "Championship Round - 3")).allMatch(MatchDataParsers::isLeagueRound);
        assertThat(List.of("League Stage - 6", "League A - 3", "Group Stage - 2", "Group A - 2", "Round of 16", "Final"))
            .noneMatch(MatchDataParsers::isLeagueRound);
        assertThat(MatchDataParsers.isLeagueRound(null)).isNull();
    }
}
