package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.matches.ApiFootballModels.FixturesResponse;
import com.matchforecast.backendv2.models.common.match.Bet365Odds;
import com.matchforecast.backendv2.models.common.match.CachedStandings;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MarketOdds;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * API-Football cevaplarının v1'deki ayrıştırıcılarla aynı sonucu verdiğini sınar.
 */
class MatchDataParsersTest {

    private static final int GALATASARAY = 645;
    private final JsonMapper json = JsonMapper.builder().build();

    @Test
    void recentMatchesFromTeamsViewNewestFirstWithoutFriendlies() {
        String body = """
            {"errors":[],"response":[
              {"fixture":{"id":1,"date":"2026-12-10T20:00:00+03:00","status":{"short":"FT"},"venue":{"city":"Istanbul, Turkey"}},
               "league":{"name":"Süper Lig"},"teams":{"home":{"id":645,"name":"Galatasaray","winner":true},"away":{"id":611,"name":"Fenerbahçe","winner":false}},
               "goals":{"home":2,"away":1}},
              {"fixture":{"id":2,"date":"2026-12-14T19:00:00+03:00","status":{"short":"PEN"},"venue":{"city":"Bern"}},
               "league":{"name":"UEFA Europa League"},"teams":{"home":{"id":10,"name":"Young Boys","winner":true},"away":{"id":645,"name":"Galatasaray","winner":false}},
               "goals":{"home":1,"away":1}},
              {"fixture":{"id":3,"date":"2026-12-16T19:00:00+03:00","status":{"short":"FT"},"venue":{"city":"Antalya"}},
               "league":{"name":"Club Friendlies"},"teams":{"home":{"id":645,"name":"Galatasaray","winner":null},"away":{"id":99,"name":"X","winner":null}},
               "goals":{"home":0,"away":0}},
              {"fixture":{"id":4,"date":"2026-12-18T19:00:00+03:00","status":{"short":"FT"},"venue":{"city":"Kayseri"}},
               "league":{"name":"Süper Lig"},"teams":{"home":{"id":20,"name":"Kayserispor","winner":null},"away":{"id":645,"name":"Galatasaray","winner":null}},
               "goals":{"home":1,"away":1}}]}
            """;

        List<TeamRecentMatch> matches = MatchDataParsers.recentMatches(json.readValue(body, FixturesResponse.class), GALATASARAY);

        assertThat(matches).extracting(TeamRecentMatch::fixtureId).containsExactly(4, 2, 1);
        assertThat(matches).extracting(TeamRecentMatch::result).containsExactly("D", "L", "W");
        assertThat(matches.get(1).isHome()).isFalse();
        assertThat(matches.get(1).opponent()).isEqualTo("Young Boys");
        assertThat(matches.get(2).venueCity()).isEqualTo("Istanbul");
        assertThat(matches.get(2).goalsFor()).isEqualTo(2);
    }

    @Test
    void nextMatchesSkipPostponedAndAreSoonestFirst() {
        String body = """
            {"errors":[],"response":[
              {"fixture":{"id":7,"date":"2026-12-28T19:00:00+03:00","status":{"short":"NS"}},"league":{"name":"Süper Lig"},
               "teams":{"home":{"id":30,"name":"Trabzonspor"},"away":{"id":645,"name":"Galatasaray"}}},
              {"fixture":{"id":6,"date":"2026-12-22T19:00:00+03:00","status":{"short":"PST"}},"league":{"name":"Süper Lig"},
               "teams":{"home":{"id":645,"name":"Galatasaray"},"away":{"id":31,"name":"Rizespor"}}},
              {"fixture":{"id":5,"date":"2026-12-24T19:00:00+03:00","status":{"short":"NS"}},"league":{"name":"Türkiye Kupası"},
               "teams":{"home":{"id":645,"name":"Galatasaray"},"away":{"id":32,"name":"Sivasspor"}}}]}
            """;

        List<TeamNextMatch> matches = MatchDataParsers.nextMatches(json.readValue(body, FixturesResponse.class), GALATASARAY);

        assertThat(matches).extracting(TeamNextMatch::fixtureId).containsExactly(5, 7);
        assertThat(matches.get(0).isHome()).isTrue();
        assertThat(matches.get(1).opponent()).isEqualTo("Trabzonspor");
        assertThat(matches.get(0).kickoff()).isEqualTo(OffsetDateTime.parse("2026-12-24T19:00:00+03:00"));
    }

    @Test
    void lineupsNeedElevenPlayers() {
        StringBuilder eleven = new StringBuilder();
        for (int i = 1; i <= 11; i++) {
            eleven.append(i == 1 ? "" : ",").append("{\"player\":{\"id\":").append(100 + i).append(",\"name\":\" Oyuncu ").append(i)
                .append("\",\"number\":").append(i).append(",\"pos\":\"").append(i == 1 ? "G" : "D").append("\"}}");
        }

        String body = "{\"errors\":[],\"response\":["
            + "{\"team\":{\"id\":645,\"name\":\"Galatasaray\"},\"coach\":{\"name\":\"Okan Buruk\"},\"formation\":\"4-2-3-1\",\"startXI\":[" + eleven + "]},"
            + "{\"team\":{\"id\":611,\"name\":\"Fenerbahçe\"},\"coach\":{\"name\":\"\"},\"formation\":\"4-4-2\",\"startXI\":[{\"player\":{\"id\":1,\"name\":\"Tek\"}}]}]}";

        List<TeamLineup> lineups = MatchDataParsers.lineups(json.readValue(body, MatchDataParsers.LineupsResponse.class));

        assertThat(lineups).hasSize(1);
        assertThat(lineups.get(0).coach()).isEqualTo("Okan Buruk");
        assertThat(lineups.get(0).players().get(0).name()).isEqualTo("Oyuncu 1");
        assertThat(lineups.get(0).players().get(0).position()).isEqualTo("Goalkeeper");
        assertThat(lineups.get(0).players().get(0).photo()).isEqualTo("https://media.api-sports.io/football/players/101.png");
        assertThat(lineups.get(0).kind()).isEqualTo(TeamLineup.OFFICIAL);
    }

    @Test
    void standingsPickMatchesGroupAndHideRepeatedLeagueName() {
        String body = """
            {"errors":[],"response":[{"league":{"name":"UEFA Europa Conference League","standings":[
              [{"rank":2,"team":{"id":2,"name":"B"},"points":4,"goalsDiff":1,"group":"Group A","all":{"played":2,"win":1,"draw":1,"lose":0,"goals":{"for":3,"against":2}}},
               {"rank":1,"team":{"id":1,"name":"A"},"points":6,"goalsDiff":4,"group":"Group A","form":"WW","all":{"played":2,"win":2,"draw":0,"lose":0,"goals":{"for":5,"against":1}},
                "home":{"played":1,"goals":{"for":3,"against":0}}}],
              [{"rank":1,"team":{"id":645,"name":"Galatasaray"},"points":9,"goalsDiff":6,"group":"UEFA Conference League","all":{"played":3,"win":3,"draw":0,"lose":0,"goals":{"for":8,"against":2}}},
               {"rank":2,"team":{"id":611,"name":"Fenerbahçe"},"points":6,"goalsDiff":2,"group":"UEFA Conference League","all":{"played":3,"win":2,"draw":0,"lose":1,"goals":{"for":5,"against":3}}}]]}}]}
            """;

        CachedStandings groups = MatchDataParsers.standingGroups(json.readValue(body, MatchDataParsers.StandingsResponse.class));
        MatchSummary match = new MatchSummary(9, OffsetDateTime.parse("2026-12-19T19:00:00+03:00"), "UEFA Europa Conference League", "World",
            "Galatasaray", "Fenerbahçe", "NS", null, null, null, null, null, 645, 611, null, null, null, null, null, 848, 2026, null);
        LeagueStandings standings = MatchDataParsers.pickGroup(groups, match);

        assertThat(groups.groups().get(0).rows()).extracting(StandingRow::team).containsExactly("A", "B");
        assertThat(groups.groups().get(0).rows().get(0).home().goalsFor()).isEqualTo(3);
        assertThat(groups.groups().get(0).rows().get(0).goalsFor()).isEqualTo(5);
        assertThat(standings.rows()).extracting(StandingRow::team).containsExactly("Galatasaray", "Fenerbahçe");
        assertThat(standings.group()).isNull();
        assertThat(MatchDataParsers.repeatsLeague("Group A", "UEFA Europa League")).isFalse();
    }

    @Test
    void marketOddsRemoveMarginAndAverageBookmakers() {
        String body = """
            {"errors":[],"response":[{"update":"2026-12-24T18:00:00+00:00","bookmakers":[
              {"id":8,"bets":[{"id":1,"values":[{"value":"Home","odd":"2.00"},{"value":"Draw","odd":"3.40"},{"value":"Away","odd":"3.80"}]},
                       {"id":5,"values":[{"value":"Over 2.5","odd":"1.80"},{"value":"Under 2.5","odd":"2.00"}]}]},
              {"bets":[{"id":1,"values":[{"value":"Home","odd":"2.10"},{"value":"Draw","odd":"3.30"},{"value":"Away","odd":"3.60"}]},
                       {"id":8,"values":[{"value":"Yes","odd":"1.00"},{"value":"No","odd":"2.00"}]}]}]}]}
            """;

        MarketOdds odds = MatchDataParsers.marketOdds(json.readValue(body, MatchDataParsers.OddsResponse.class));

        assertThat(odds.bookmakers()).isEqualTo(2);
        assertThat(odds.bet365()).isEqualTo(new Bet365Odds(2.0, 3.4, 3.8, 1.8, 2.0, null, null, null, null, null, "2026-12-24T18:00:00+00:00"));
        assertThat(odds.home().averageOdd()).isEqualTo(2.05);
        double total = odds.home().probability() + odds.draw().probability() + odds.away().probability();
        assertThat(total).isCloseTo(1.0, within(1e-9));
        assertThat(odds.over25().probability()).isCloseTo((1 / 1.8) / (1 / 1.8 + 1 / 2.0), within(1e-9));
        // Oranı 1.00 olan seçenek geçersiz: o şirketin KG pazarı atlanır, başka şirket olmadığı için null
        assertThat(odds.bttsYes()).isNull();
        assertThat(MatchDataParsers.marketOdds(json.readValue("{\"errors\":[],\"response\":[]}", MatchDataParsers.OddsResponse.class)))
            .isEqualTo(MarketOdds.EMPTY);
    }
}