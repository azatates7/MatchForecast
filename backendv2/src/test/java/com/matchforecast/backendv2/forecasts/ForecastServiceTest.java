package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyBoolean;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.math.BigDecimal;
import java.time.Clock;
import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;

import com.matchforecast.backendv2.ai.AiCalls;
import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.AbsenceReport;
import com.matchforecast.backendv2.forecasts.engine.AbsenceReport.TeamAbsence;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.Text;
import com.matchforecast.backendv2.forecasts.engine.TeamForm;
import com.matchforecast.backendv2.matches.MatchData.TeamRecentMatch;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchSummary;
import com.matchforecast.backendv2.messaging.ForecastPublisher;
import org.junit.jupiter.api.Test;
import org.mockito.ArgumentCaptor;
import org.springframework.http.HttpStatus;
import tools.jackson.databind.json.JsonMapper;

/**
 * Tahmin akışı: kapalı maç, hazır tahmin ve yeni üretim; API-Football, Gemini, Redis ve veritabanı taklit edilir.
 */
class ForecastServiceTest {

    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-20T12:00:00+03:00");
    private static final String AI_JSON = """
        {"summary":"Dengeli maç.","summaryEn":"Balanced match.",
         "homeGoals":{"expected":1.6,"reasoning":"Ev güçlü.","reasoningEn":"Strong home."},
         "awayGoals":{"expected":1.0,"reasoning":"Deplasman zayıf.","reasoningEn":"Weak away."},
         "firstHalfGoals":{"expected":1.1,"reasoning":"Temkinli.","reasoningEn":"Cautious."},
         "corners":{"expected":10.2,"reasoning":"Kanat.","reasoningEn":"Wings."},
         "yellowCards":{"expected":4.6,"reasoning":"Sert.","reasoningEn":"Physical."},
         "redCards":{"expected":0.2,"reasoning":"Ortalama.","reasoningEn":"Average."},
         "penalties":{"expected":0.3,"reasoning":"Ortalama.","reasoningEn":"Average."}}
        """;

    private final MatchProvider matches = mock(MatchProvider.class);
    private final MatchDataProvider data = mock(MatchDataProvider.class);
    private final ForecastReader reader = mock(ForecastReader.class);
    private final ForecastPublisher publisher = mock(ForecastPublisher.class);
    private final AiCalls ai = mock(AiCalls.class);
    private final SquadValues squadValues = mock(SquadValues.class);
    private final V2Cache cache = mock(V2Cache.class);
    private final AbsenceReports absenceReports = mock(AbsenceReports.class);
    private final AiProperties aiProperties = new AiProperties(8000, 200,
        new AiProperties.Gemini("https://example.test/", "key", "gemini-3.1-flash-lite", "low", new BigDecimal("0.25"), new BigDecimal("1.5")));
    private final ForecastProperties options = new ForecastProperties(10, 55, 98, 51, 52, -0.1, 40, 20, true, 0.5, 5, 4, 20, 10, 1.5, 1.5);
    private final ForecastService service = new ForecastService(matches, data, reader, publisher, ai, aiProperties, options, squadValues, cache,
        absenceReports, mock(FeaturedOutcomes.class), JsonMapper.builder().build(), Clock.fixed(Instant.from(NOW), ZoneOffset.UTC), 60);

    private static MatchSummary match(String status, OffsetDateTime kickoff, Integer elapsed) {
        return new MatchSummary(77, kickoff, "Süper Lig", "Turkey", "Galatasaray", "Fenerbahce", status, elapsed, null, null, null, null, 645, 611,
            null, null, "RAMS Park", "Istanbul", null, 203, 2026, "Regular Season - 17");
    }

    @Test
    void closedReasonFollowsV1Rules() {
        OffsetDateTime kickoff = NOW.minusMinutes(80);

        assertThat(ForecastService.closedReason(match("NS", NOW.plusHours(2), null), NOW)).isNull();
        assertThat(ForecastService.closedReason(match("FT", kickoff, 90), NOW)).isEqualTo("finished");
        assertThat(ForecastService.closedReason(match("NS", NOW.minusHours(4), null), NOW)).isEqualTo("finished");
        assertThat(ForecastService.closedReason(match("PST", kickoff, null), NOW)).isEqualTo("cancelled");
        assertThat(ForecastService.closedReason(match("SUSP", kickoff, 30), NOW)).isEqualTo("suspended");
        assertThat(ForecastService.closedReason(match("HT", kickoff, 45), NOW)).isNull();
        assertThat(ForecastService.closedReason(match("2H", kickoff, 58), NOW)).isNull();
        assertThat(ForecastService.closedReason(match("2H", kickoff, 61), NOW)).isEqualTo("late");
        // Dakika yoksa: 80 dk − 15 dk devre arası = 65 > 60
        assertThat(ForecastService.closedReason(match("2H", kickoff, null), NOW)).isEqualTo("late");
        assertThat(ForecastService.closedReason(match("ET", kickoff, 95), NOW)).isEqualTo("late");
    }

    @Test
    void closedMatchIsRejectedWithoutAi() {
        assertThatThrownBy(() -> service.forecast(match("FT", NOW.minusHours(2), 90), "azat"))
            .isInstanceOf(ForecastException.class)
            .satisfies(ex -> assertThat(((ForecastException) ex).getStatus()).isEqualTo(HttpStatus.CONFLICT));
        verify(ai, never()).complete(anyInt(), anyString(), anyString(), anyString(), anyBoolean());
    }

    @Test
    void savedForecastIsReturnedAndRecordedAsView() {
        Map<String, Object> saved = new HashMap<>(Map.of("match", Map.of("homeTeam", "Galatasaray", "awayTeam", "Fenerbahce")));
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.of(saved));

        Map<String, Object> result = service.forecast(match("NS", NOW.plusHours(3), null), "azat");

        assertThat(result).isSameAs(saved);
        verify(squadValues).apply(saved, "Galatasaray", "Fenerbahce");
        verify(publisher).publishView(eq(77), any(), any());
        verify(ai, never()).complete(anyInt(), anyString(), anyString(), anyString(), anyBoolean());
    }

    @Test
    void newForecastIsGeneratedSavedAndCached() {
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.empty());
        when(data.recentMatches(645)).thenReturn(List.of(
            new TeamRecentMatch(NOW.minusDays(4), "Süper Lig", "W", 1, "Samsunspor", true, 3, 1, null, null)));
        when(data.recentMatches(611)).thenThrow(new IllegalStateException("API down"));
        when(data.nextMatches(anyInt())).thenReturn(List.of());
        when(ai.complete(eq(77), eq("Forecast"), anyString(), anyString(), eq(false))).thenReturn(new AiCompletion(AI_JSON, 1000, 300));
        // Araştırma: deplasman takımının formu (API verisi yok) ve bir eksik oyuncu.
        TeamForm researchedAway = new TeamForm("Fenerbahce", "LDW", null, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null);
        when(absenceReports.get(any())).thenReturn(new AbsenceReport(AbsenceReport.READY,
            List.of(new TeamAbsence("Fenerbahce", "Dzeko", "Injured", new Text("Diz sakatlığı", "Knee injury"), null, null, null, null)),
            List.of(), NOW, null, List.of(researchedAway), null, null, null));

        Map<String, Object> result = service.forecast(match("NS", NOW.plusHours(3), null), "azat");

        assertThat(result).containsKeys("match", "summary", "outcomes", "stats", "predictions", "generatedAt", "absences", "market", "lineups");
        assertThat((List<?>) result.get("predictions")).isNotEmpty();
        assertThat(result.get("summary")).isEqualTo(Map.of("tr", "Dengeli maç.", "en", "Balanced match."));
        assertThat(result.get("market")).isNull();
        @SuppressWarnings("unchecked")
        Map<String, Object> absences = (Map<String, Object>) result.get("absences");
        assertThat(absences.get("state")).isEqualTo("Ready");
        assertThat((List<?>) absences.get("form")).hasSize(2);
        assertThat((List<?>) absences.get("players")).hasSize(1);

        ArgumentCaptor<String> prompt = ArgumentCaptor.forClass(String.class);
        verify(ai).complete(eq(77), eq("Forecast"), anyString(), prompt.capture(), eq(false));
        assertThat(prompt.getValue()).contains("Eksik oyuncular (maç günü resmi açıklamalar):", "- Fenerbahce: Dzeko (sakat, Diz sakatlığı)",
            "- Fenerbahce: son 3 maç (en yeni önce) M B G.");

        ArgumentCaptor<String> json = ArgumentCaptor.forClass(String.class);
        verify(publisher).publishForecast(json.capture(), eq("Gemini"), eq("gemini-3.1-flash-lite"), any());
        assertThat(json.getValue()).contains("\"metric\":\"TotalGoals\"").contains("\"homeTeam\":\"Galatasaray\"");
        verify(cache).set(eq("forecast:77"), eq(result), any());
        // Resmi 11 maça 60 dakikadan fazla varken sorulmaz.
        verify(data, never()).lineups(anyInt());
    }

    @Test
    void existingSecondHalfIsReturnedWithoutAi() {
        Map<String, Object> saved = new HashMap<>(Map.of("match", Map.of("homeTeam", "Galatasaray", "awayTeam", "Fenerbahce"),
            "secondHalf", Map.of("goalYes", 70)));
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.of(saved));

        assertThat(service.secondHalf(77, "azat")).isSameAs(saved);
        verify(matches, never()).getMatch(anyInt());
        verify(ai, never()).complete(anyInt(), anyString(), anyString(), anyString(), anyBoolean());
    }

    @Test
    void secondHalfOpensOnlyAtHalfTimeAndNeedsPreMatchForecast() {
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.empty());
        when(matches.getMatch(77)).thenReturn(Optional.of(match("1H", NOW.minusMinutes(30), 30)));

        assertThatThrownBy(() -> service.secondHalf(77, "azat"))
            .isInstanceOf(ForecastException.class)
            .hasMessageContaining("devre arasında açılır");

        when(matches.getMatch(77)).thenReturn(Optional.of(match("HT", NOW.minusMinutes(50), 45)));

        assertThatThrownBy(() -> service.secondHalf(77, "azat"))
            .isInstanceOf(ForecastException.class)
            .hasMessageContaining("maç öncesi analizi yok")
            .satisfies(ex -> assertThat(((ForecastException) ex).getStatus()).isEqualTo(HttpStatus.CONFLICT));
        verify(ai, never()).complete(anyInt(), anyString(), anyString(), anyString(), anyBoolean());
    }

    @Test
    void secondHalfIsGeneratedAtHalfTimeSavedAndCached() {
        Map<String, Object> saved = new HashMap<>(Map.of("match", Map.of("id", 77, "kickoff", "2026-12-21T19:00:00+03:00",
            "homeTeam", "Galatasaray", "awayTeam", "Fenerbahce"), "outcomes", Map.of("home", 50, "draw", 25, "away", 25)));
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.of(saved));
        when(matches.getMatch(77)).thenReturn(Optional.of(match("HT", NOW.minusMinutes(50), 45)));
        when(data.events(any())).thenThrow(new IllegalStateException("quota"));
        when(ai.complete(eq(77), eq("SecondHalf"), anyString(), anyString(), eq(true))).thenReturn(new AiCompletion(
            "{\"homeGoals\": 0.8, \"awayGoals\": 0.6, \"corners\": 4.6, \"yellowCards\": 2.2, \"summary\": \"a\", \"summaryEn\": \"b\"}", 10, 10));

        Map<String, Object> result = service.secondHalf(77, "azat");

        assertThat(result.get("secondHalf")).isInstanceOf(Map.class);
        assertThat(((Map<?, ?>) result.get("secondHalf")).get("cornersLine")).isEqualTo(4.5);
        assertThat(result.get("outcomes")).isEqualTo(Map.of("home", 50, "draw", 25, "away", 25));
        verify(cache).set(eq("forecast:77"), eq(result), any());
        verify(publisher).publishForecast(anyString(), eq("Gemini"), anyString(), any());
    }
}