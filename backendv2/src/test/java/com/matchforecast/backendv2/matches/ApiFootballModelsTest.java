package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;

import com.matchforecast.backendv2.matches.ApiFootballModels.FixturesResponse;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * API-Football fikstür cevabının v1'deki ParseFixture ile aynı şekilde okunmasını sınar.
 */
class ApiFootballModelsTest {

    private final JsonMapper json = JsonMapper.builder().build();

    @Test
    void parsesFixtureLikeV1() {
        // API-Football v3 fixtures cevabından kısaltılmış örnek; fazladan alanlar yok sayılır.
        String body = """
            {"get":"fixtures","errors":[],"results":1,"response":[{
              "fixture":{"id":1234,"referee":"Halil Umut Meler, Turkey","timezone":"Europe/Istanbul",
                "date":"2026-12-19T19:00:00+03:00","venue":{"id":1,"name":"RAMS Park","city":"Istanbul, Turkey"},
                "status":{"long":"Second Half","short":"2H","elapsed":67,"extra":null}},
              "league":{"id":203,"name":"Süper Lig","country":"Turkey","season":2026,"round":" Regular Season - 15 "},
              "teams":{"home":{"id":645,"name":"Galatasaray","winner":null},"away":{"id":611,"name":"Fenerbahçe","winner":null}},
              "goals":{"home":1,"away":0},
              "score":{"halftime":{"home":1,"away":0},"fulltime":{"home":null,"away":null}}}]}
            """;

        FixturesResponse response = json.readValue(body, FixturesResponse.class);
        MatchSummary match = ApiFootballModels.toSummary(response.response().get(0));

        assertThat(ApiFootballClient.errorOf(response.errors())).isNull();
        assertThat(match.id()).isEqualTo(1234);
        assertThat(match.kickoff()).isEqualTo(OffsetDateTime.parse("2026-12-19T19:00:00+03:00"));
        assertThat(match.status()).isEqualTo("2H");
        assertThat(match.elapsed()).isEqualTo(67);
        assertThat(match.elapsedExtra()).isNull();
        assertThat(match.referee()).isEqualTo("Halil Umut Meler");
        assertThat(match.refereeCountry()).isEqualTo("tr");
        assertThat(match.venueCity()).isEqualTo("Istanbul");
        assertThat(match.round()).isEqualTo("Regular Season - 15");
        assertThat(match.homeGoals()).isEqualTo(1);
        assertThat(match.halftimeHome()).isEqualTo(1);
        assertThat(match.homeTeamId()).isEqualTo(645);
    }

    @Test
    void notStartedMatchHasNoScoreAndUnknownRefereeCountryIsNull() {
        String body = """
            {"errors":[],"response":[{
              "fixture":{"id":5,"referee":"John Smith","date":"2026-12-20T16:00:00+03:00","venue":{"name":null,"city":null},
                "status":{"short":"NS","elapsed":null,"extra":null}},
              "league":{"id":39,"name":"Premier League","country":"England","season":2026,"round":""},
              "teams":{"home":{"id":1,"name":"A"},"away":{"id":2,"name":"B"}},
              "goals":{"home":null,"away":null},
              "score":{"halftime":{"home":null,"away":null}}}]}
            """;

        MatchSummary match = ApiFootballModels.toSummary(json.readValue(body, FixturesResponse.class).response().get(0));

        assertThat(match.homeGoals()).isNull();
        assertThat(match.referee()).isEqualTo("John Smith");
        assertThat(match.refereeCountry()).isNull();
        assertThat(match.venueName()).isNull();
        assertThat(match.round()).isNull();
    }

    @Test
    void knownApiFootballErrorsMapToClientStatuses() {
        String plan = "{\"errors\":{\"plan\":\"Free plans do not have access to this date\"},\"response\":[]}";
        String quota = "{\"errors\":{\"requests\":\"You have reached the request limit for the day\"},\"response\":[]}";
        String token = "{\"errors\":{\"token\":\"Error/Missing application key\"},\"response\":[]}";

        assertThat(ApiFootballClient.errorOf(json.readValue(plan, FixturesResponse.class).errors()).getStatus().value()).isEqualTo(400);
        assertThat(ApiFootballClient.errorOf(json.readValue(quota, FixturesResponse.class).errors()).getStatus().value()).isEqualTo(429);
        assertThat(ApiFootballClient.errorOf(json.readValue(token, FixturesResponse.class).errors()).getStatus().value()).isEqualTo(502);
    }
}