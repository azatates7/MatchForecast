package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchEvent;
import com.matchforecast.backendv2.models.common.match.MatchStatistics;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Maç detayı: olay, istatistik ve canlı puan durumu kuralları v1'deki ApiFootballOddsProvider ile aynı.
 */
class MatchDetailsTest {

    private final JsonMapper json = JsonMapper.builder().build();

    private static MatchSummary match(String status, Integer homeGoals, Integer awayGoals, Integer elapsed) {
        return new MatchSummary(9, OffsetDateTime.parse("2026-12-21T19:00:00+03:00"), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", status,
            elapsed, null, null, homeGoals, awayGoals, 645, 611, null, null, null, null, null, 203, 2026, null);
    }

    @Test
    void eventsAreOrderedScoredAndSubstitutionsUseTheLineup() {
        String body = """
            {"errors":[],"response":[
              {"time":{"elapsed":70,"extra":null},"team":{"id":645,"name":"Galatasaray"},"player":{"id":2,"name":"Bench"},"assist":{"id":1,"name":"Starter"},"type":"subst","detail":"Substitution 1"},
              {"time":{"elapsed":10,"extra":null},"team":{"id":645,"name":"Galatasaray"},"player":{"id":1,"name":"Starter"},"assist":{"id":3,"name":"Helper"},"type":"Goal","detail":"Normal Goal"},
              {"time":{"elapsed":45,"extra":2},"team":{"id":611,"name":"Fenerbahçe"},"player":{"id":5,"name":" Defender "},"assist":{"id":null,"name":null},"type":"Goal","detail":"Own Goal"},
              {"time":{"elapsed":50,"extra":null},"team":{"id":611,"name":"Fenerbahçe"},"player":{"id":6,"name":"Mid"},"type":"Card","detail":"Yellow Card","comments":"Foul"},
              {"time":{"elapsed":120,"extra":null},"team":{"id":645,"name":"Galatasaray"},"player":{"id":1,"name":"Starter"},"type":"Goal","detail":"Penalty","comments":"Penalty Shootout"},
              {"time":{"elapsed":60,"extra":null},"team":{"id":999,"name":"Other"},"player":{"id":7,"name":"X"},"type":"Goal","detail":"Normal Goal"}
            ]}
            """;
        List<TeamLineup> lineups = List.of(new TeamLineup("Galatasaray", "4-4-2", List.of(new LineupPlayer("Starter", 9, "Attacker", 1, null)), TeamLineup.OFFICIAL, null));

        List<MatchEvent> events = MatchDetails.events(json.readValue(body, MatchDetails.EventsResponse.class), match("FT", 2, 0, 90), lineups);

        assertThat(events).extracting(MatchEvent::type).containsExactly("Goal", "OwnGoal", "YellowCard", "Substitution");
        assertThat(events.get(0).related()).isEqualTo("Helper");
        // Fenerbahçe oyuncusunun kendi kalesine golü skoru 2-0 yapar (rakibe yazılan yorum maçın skoruyla tutar).
        assertThat(events.get(0).score()).isEqualTo("1-0");
        assertThat(events.get(1).score()).isEqualTo("2-0");
        assertThat(events.get(1).player()).isEqualTo("Defender");
        assertThat(events.get(2).detail()).isEqualTo("Foul");
        // API player=Bench, assist=Starter; sahada olan Starter çıkan sayılır.
        assertThat(events.get(3).player()).isEqualTo("Bench");
        assertThat(events.get(3).related()).isEqualTo("Starter");
    }

    @Test
    void statisticsMatchTeamsByIdAndReadPercentages() {
        String body = """
            {"errors":[],"response":[
              {"team":{"id":611},"statistics":[{"type":"Ball Possession","value":"45%"},{"type":"Total Shots","value":8},{"type":"expected_goals","value":"0.82"}]},
              {"team":{"id":645},"statistics":[{"type":"Ball Possession","value":"55%"},{"type":"Total Shots","value":12},{"type":"Red Cards","value":null}]}
            ]}
            """;

        MatchStatistics statistics = MatchDetails.statistics(json.readValue(body, MatchDetails.StatisticsResponse.class), match("2H", 1, 0, 60));

        assertThat(statistics.home().possession()).isEqualTo(55);
        assertThat(statistics.home().shots()).isEqualTo(12);
        assertThat(statistics.home().redCards()).isNull();
        assertThat(statistics.away().expectedGoals()).isEqualTo(0.82);
        assertThat(MatchDetails.statistics(json.readValue("{\"errors\":[],\"response\":[]}", MatchDetails.StatisticsResponse.class), match("2H", 1, 0, 60)))
            .isNull();
    }

    @Test
    void liveScoresReorderTheTable() {
        LeagueStandings standings = new LeagueStandings("Süper Lig", null, List.of(
            row(1, 611, "Fenerbahçe", 30, "Champions League"),
            row(2, 645, "Galatasaray", 29, "Europa League"),
            row(3, 10, "Other", 20, null)), false);

        LeagueStandings live = MatchDetails.applyLive(standings, List.of(match("2H", 2, 1, 67), match("2H", 2, 1, 67)));

        assertThat(live.live()).isTrue();
        assertThat(live.rows()).extracting(StandingRow::team).containsExactly("Galatasaray", "Fenerbahçe", "Other");
        assertThat(live.rows().get(0).points()).isEqualTo(32);
        assertThat(live.rows().get(0).description()).isEqualTo("Champions League");
        assertThat(live.rows().get(0).rankChange()).isEqualTo(1);
        assertThat(live.rows().get(0).liveScore()).isEqualTo("2-1");
        assertThat(live.rows().get(1).liveVs()).isEqualTo("Galatasaray");
        assertThat(live.rows().get(1).played()).isEqualTo(11);

        assertThat(MatchDetails.applyLive(standings, List.of(match("NS", null, null, null)))).isSameAs(standings);
    }

    private static StandingRow row(int rank, int teamId, String team, int points, String description) {
        return new StandingRow(rank, teamId, team, null, 10, 0, 0, 0, 20, 10, 10, points, null, description, null, null, null, null, null, null);
    }
}