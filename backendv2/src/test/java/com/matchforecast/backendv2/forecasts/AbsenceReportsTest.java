package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.times;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.List;

import com.matchforecast.backendv2.config.AbsencesProperties;
import com.matchforecast.backendv2.forecasts.absences.AbsenceResearcher;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.mockito.ArgumentCaptor;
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

    private final AbsenceResearcher researcher = mock(AbsenceResearcher.class);

    @BeforeEach
    void keepCachedReports() {
        when(researcher.supplement(any(), any())).thenAnswer(call -> call.getArgument(1));
    }

    private static MatchSummary match(String kickoff) {
        return new MatchSummary(77, OffsetDateTime.parse(kickoff), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahce", "NS", null, null, null,
            null, null, 645, 611, null, null, null, null, null, 203, 2026, null);
    }

    private AbsenceReports reports(boolean enabled) {
        return new AbsenceReports(redis, CLOCK, "MatchForecast:", new AbsencesProperties(enabled, "", "low", 2, 24, 1440, null, 5000, 5000, true), researcher);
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
    void evictKeepsV1ReportsWhenResearchIsOff() {
        reports(true).evict(77);
        verifyNoInteractions(redis);

        when(researcher.isEnabled()).thenReturn(true);
        reports(true).evict(77);
        verify(redis).delete(List.of("MatchForecast:absences:v1:77", "MatchForecast:absences:v1:pre:77"));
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

    @Test
    void searchesOnceAndCachesInV1Format() {
        when(redis.opsForValue()).thenReturn(values);
        when(researcher.isEnabled()).thenReturn(true);
        when(researcher.search(any(), eq(0))).thenReturn(new AbsenceReport("Ready", List.of(), List.of(), OffsetDateTime.parse("2026-12-20T12:00:00+03:00"),
            null, null, null, "TRT Spor", 40));

        assertThat(reports(true).get(match("2026-12-20T20:00:00+03:00")).broadcast()).isEqualTo("TRT Spor");

        ArgumentCaptor<String> json = ArgumentCaptor.forClass(String.class);
        verify(values).set(eq("MatchForecast:absences:v1:77"), json.capture(), eq(Duration.ofDays(1)));
        assertThat(json.getValue()).contains("\"State\":\"Ready\"", "\"CheckedAt\":\"2026-12-20T12:00:00+03:00\"", "\"GlobalInterest\":40");

        when(values.get("MatchForecast:absences:v1:77")).thenReturn(json.getValue());
        assertThat(reports(true).get(match("2026-12-20T20:00:00+03:00")).globalInterest()).isEqualTo(40);
        verify(researcher, times(1)).search(any(), anyInt());
    }

    @Test
    void preliminarySearchExpiresAtTheStartOfTheMatchDay() {
        when(redis.opsForValue()).thenReturn(values);
        when(researcher.isEnabled()).thenReturn(true);
        when(researcher.search(any(), eq(1))).thenReturn(new AbsenceReport("Preliminary", List.of(), List.of(), null, null, null, null, null, null));

        reports(true).get(match("2026-12-21T20:00:00+03:00"));

        verify(values).set(eq("MatchForecast:absences:v1:pre:77"), anyString(), eq(Duration.ofHours(12)));
    }

    @Test
    void failedOrLimitedSearchIsRememberedForFifteenMinutes() {
        when(redis.opsForValue()).thenReturn(values);
        when(researcher.isEnabled()).thenReturn(true);
        when(researcher.search(any(), anyInt())).thenThrow(new IllegalStateException("x"));

        assertThat(reports(true).get(match("2026-12-20T20:00:00+03:00")).state()).isEqualTo("Unavailable");
        when(researcher.monthlyLimitReached()).thenReturn(true);
        assertThat(reports(true).get(match("2026-12-20T20:00:00+03:00")).state()).isEqualTo("Unavailable");

        verify(values, times(2)).set(eq("MatchForecast:absences:v1:77"), anyString(), eq(Duration.ofMinutes(15)));
        verify(researcher, times(1)).search(any(), anyInt());
    }
}
