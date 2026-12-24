package com.matchforecast.backendv2.accuracy;

import static org.assertj.core.api.Assertions.assertThat;

import com.matchforecast.backendv2.accuracy.FixtureResults.FixtureResult;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * API-Football maç sonucunun okunması (v1'deki AccuracyTests örnekleri).
 */
class FixtureResultsTest {

    private static FixtureResult parse(String fixture) {
        return FixtureResults.parse(JsonMapper.builder().build().readValue("{\"errors\":[],\"response\":[" + fixture + "]}", FixtureResults.Response.class)).get(0);
    }

    @Test
    void readsRegularTimeScoreAndYellowCards() {
        FixtureResult result = parse("""
            { "fixture": { "id": 78, "status": { "short": "FT" } }, "teams": { "home": { "id": 10 }, "away": { "id": 20 } },
              "score": { "halftime": { "home": 1, "away": 0 }, "fulltime": { "home": 2, "away": 1 } },
              "statistics": [
                { "team": { "id": 20 }, "statistics": [ { "type": "Fouls", "value": 14 }, { "type": "Yellow Cards", "value": 3 } ] },
                { "team": { "id": 10 }, "statistics": [ { "type": "Yellow Cards", "value": null } ] } ] }
            """);

        // Null değer = kart yok
        assertThat(result).isEqualTo(new FixtureResult(78, "FT", 2, 1, 1, 0, 0, 3));
    }

    @Test
    void countsYellowCardsFromEventsWithoutStatistics() {
        for (String status : new String[] {"FT", "AET"}) {
            FixtureResult result = parse("""
                { "fixture": { "id": 80, "status": { "short": "%s" } }, "teams": { "home": { "id": 1 }, "away": { "id": 2 } },
                  "score": { "fulltime": { "home": 1, "away": 1 } }, "statistics": [],
                  "events": [
                    { "time": { "elapsed": 10 }, "team": { "id": 1 }, "type": "Card", "detail": "Yellow Card" },
                    { "time": { "elapsed": 40 }, "team": { "id": 2 }, "type": "Card", "detail": "Yellow Card" },
                    { "time": { "elapsed": 90, "extra": 3 }, "team": { "id": 2 }, "type": "Card", "detail": "Yellow Card" },
                    { "time": { "elapsed": 91 }, "team": { "id": 1 }, "type": "Card", "detail": "Yellow Card" },
                    { "time": { "elapsed": 70 }, "team": { "id": 1 }, "type": "Card", "detail": "Red Card" } ] }
                """.formatted(status));

            assertThat(result.homeYellowCards()).isEqualTo(1);
            assertThat(result.awayYellowCards()).isEqualTo(2);
        }
    }

    @Test
    void yellowCardsStayUnknownWithoutStatistics() {
        FixtureResult result = parse("""
            { "fixture": { "id": 79, "status": { "short": "FT" } }, "teams": { "home": { "id": 1 }, "away": { "id": 2 } },
              "score": { "fulltime": { "home": 0, "away": 0 } }, "statistics": [] }
            """);

        assertThat(result.homeGoals()).isZero();
        assertThat(result.halfTimeHomeGoals()).isNull();
        assertThat(result.homeYellowCards()).isNull();
        assertThat(result.awayYellowCards()).isNull();
    }
}
