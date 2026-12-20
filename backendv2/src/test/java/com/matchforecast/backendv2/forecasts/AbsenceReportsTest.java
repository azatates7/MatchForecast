package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Instant;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;

import com.matchforecast.backendv2.forecasts.engine.AbsenceReport;
import com.matchforecast.backendv2.matches.MatchSummary;
import org.junit.jupiter.api.Test;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.ValueOperations;

/**
 * V1'in Redis'teki eksik oyuncu raporunun okunması; JSON v1 önbelleğinin biçiminde (.NET varsayılanı: PascalCase).
 */
class AbsenceReportsTest {

    // İstanbul: 20 Aralık 12:00
    private static final Clock CLOCK = Clock.fixed(Instant.parse("2026-12-20T09:00:00Z"), ZoneOffset.UTC);

    private static final String V1_JSON = """
        {"State":"Ready","Players":[{"Team":"Fenerbahce","Player":"Edin Dzeko","Status":"Injured","Reason":{"Tr":"Diz sakatlığı","En":"Knee injury"},
          "PlayerId":null,"Position":"Attacker","Number":9,"Photo":null}],
         "Sources":[{"Title":"fenerbahce.org","Url":"https://www.fenerbahce.org/haber"}],"CheckedAt":"2026-12-20T00:15:03.1234567+03:00",
         "Referee":{"Name":"Halil Umut Meler","Matches":12,"YellowPerMatch":4.8,"RedPerMatch":0.2,"PenaltiesPerMatch":0.3,"FoulsPerMatch":null,
          "Style":{"Tr":"Sert müdahaleye hızlı kart gösterir.","En":"Quick to card."},"Strictness":"Balanced","Var":"Ali Şansalan","Avar":null,
          "Photo":null,"PhotoSource":null,"Country":"Turkey"},
         "Form":[{"Team":"Fenerbahce","Last5":"WWDLW","LeaguePosition":null,"VenueMatches":null,"VenueGoalsFor":null,"VenueGoalsAgainst":null,
          "LastMatchDate":"2026-12-16","LastMatchCompetition":"UEFA Avrupa Ligi","SquadValueEur":null,"Recent":null,"VenueForm":null,"Streaks":null,
          "KeyPlayers":null,"RestedRegulars":null}],
         "Lineups":[{"Team":"Galatasaray","Formation":"4-2-3-1","Players":[{"Name":"Muslera","Number":null,"Position":null,"PlayerId":null,"Photo":null}],
          "Kind":"Probable","Coach":null}],
         "Broadcast":"beIN SPORTS 1","GlobalInterest":72}
        """;

    private final StringRedisTemplate redis = mock(StringRedisTemplate.class);
    @SuppressWarnings("unchecked")
    private final ValueOperations<String, String> values = mock(ValueOperations.class);

    private static MatchSummary match(String kickoff) {
        return new MatchSummary(77, OffsetDateTime.parse(kickoff), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahce", "NS", null, null, null,
            null, null, 645, 611, null, null, null, null, null, 203, 2026, null);
    }

    private AbsenceReports reports(boolean enabled) {
        return new AbsenceReports(redis, CLOCK, "MatchForecast:", enabled, 2);
    }

    @Test
    void readsV1MatchDayReport() {
        when(redis.opsForValue()).thenReturn(values);
        when(values.get("MatchForecast:absences:v1:77")).thenReturn(V1_JSON);

        AbsenceReport report = reports(true).get(match("2026-12-20T20:00:00+03:00"));

        assertThat(report.state()).isEqualTo("Ready");
        assertThat(report.players()).singleElement().satisfies(p -> {
            assertThat(p.player()).isEqualTo("Edin Dzeko");
            assertThat(p.reason().tr()).isEqualTo("Diz sakatlığı");
            assertThat(p.position()).isEqualTo("Attacker");
        });
        assertThat(report.referee().yellowPerMatch()).isEqualTo(4.8);
        assertThat(report.referee().var()).isEqualTo("Ali Şansalan");
        assertThat(report.form()).singleElement().satisfies(f -> assertThat(f.lastMatchDate()).isEqualTo(LocalDate.of(2026, 12, 16)));
        assertThat(report.lineups().get(0).kind()).isEqualTo("Probable");
        assertThat(report.globalInterest()).isEqualTo(72);
    }

    @Test
    void fallsBackToPreliminaryReport() {
        when(redis.opsForValue()).thenReturn(values);
        when(values.get("MatchForecast:absences:v1:pre:77")).thenReturn(V1_JSON.replace("\"Ready\"", "\"Preliminary\""));

        assertThat(reports(true).get(match("2026-12-22T20:00:00+03:00")).state()).isEqualTo("Preliminary");
    }

    @Test
    void disabledFarAwayMissingAndBrokenReports() {
        assertThat(reports(false).get(match("2026-12-20T20:00:00+03:00")).state()).isEqualTo("Unavailable");
        assertThat(reports(true).get(match("2026-12-25T20:00:00+03:00")).state()).isEqualTo("Pending");
        verifyNoInteractions(redis);

        when(redis.opsForValue()).thenReturn(values);
        assertThat(reports(true).get(match("2026-12-20T20:00:00+03:00")).state()).isEqualTo("Unavailable");
        when(values.get("MatchForecast:absences:v1:77")).thenReturn("{broken");
        assertThat(reports(true).get(match("2026-12-20T20:00:00+03:00")).state()).isEqualTo("Unavailable");
    }
}