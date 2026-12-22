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
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.ai.AiCalls;
import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.EngineSamples;
import com.matchforecast.backendv2.forecasts.engine.ForecastCalibration;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.geo.CityDistances;
import com.matchforecast.backendv2.matches.Coaches;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.messaging.ForecastPublisher;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MarketOdds;
import com.matchforecast.backendv2.models.common.match.MarketPrice;
import com.matchforecast.backendv2.models.common.match.MatchCoaches;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.MatchWeather;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.models.common.match.VenueRecord;
import com.matchforecast.backendv2.models.common.message.ForecastRequestInfo;
import com.matchforecast.backendv2.referees.RefereeRecords.RefereeFixture;
import com.matchforecast.backendv2.referees.RefereeRecords;
import com.matchforecast.backendv2.weather.OpenMeteoWeather;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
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
    private final Coaches coaches = mock(Coaches.class);
    private final RefereeRecords refereeRecords = mock(RefereeRecords.class);
    private final OpenMeteoWeather weather = mock(OpenMeteoWeather.class);
    private final CityDistances distances = mock(CityDistances.class);
    private final ForecastCalibrationStore calibrations = mock(ForecastCalibrationStore.class);
    private final AiProperties aiProperties = new AiProperties(8000, 200,
        new AiProperties.Gemini("https://example.test/", "key", "gemini-3.1-flash-lite", "low", new BigDecimal("0.25"), new BigDecimal("1.5")));
    private final ForecastProperties options = EngineSamples.options(10, 55, 98);
    private final ForecastService service = new ForecastService(matches, data, reader, publisher, ai, aiProperties, options, squadValues, cache,
        absenceReports, mock(FeaturedOutcomes.class), coaches, refereeRecords, weather, distances, calibrations, JsonMapper.builder().build(),
        Clock.fixed(Instant.from(NOW), ZoneOffset.UTC), 45);

    @BeforeEach
    void noCalibration() {
        when(calibrations.get()).thenReturn(ForecastCalibration.EMPTY);
    }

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
            List.of(new TeamAbsence("Fenerbahce", "Dzeko", "Injured", new LocalizedText("Diz sakatlığı", "Knee injury"), null, null, null, null)),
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
        // Resmi 11 maça 45 dakikadan fazla varken sorulmaz.
        verify(data, never()).lineups(anyInt());
    }

    @Test
    void reanalyzeClearsInputsAndSkipsTheSavedForecastAndDailyLimit() {
        MatchSummary cached = match("NS", NOW.plusHours(3), null);
        MatchSummary current = match("NS", NOW.plusHours(4), null);
        when(matches.getMatch(77)).thenReturn(Optional.of(current));
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.of(new HashMap<>(Map.of("summary", "eski"))));
        when(absenceReports.get(any())).thenReturn(AbsenceReport.unavailable());
        when(ai.complete(eq(77), eq("Forecast"), anyString(), anyString(), eq(true))).thenReturn(new AiCompletion(AI_JSON, 1000, 300));

        Map<String, Object> result = service.reanalyze(cached, "admin");

        assertThat(result.get("summary")).isEqualTo(Map.of("tr", "Dengeli maç.", "en", "Balanced match."));
        verify(matches).evict(77);
        verify(data).evictInputs(current);
        verify(weather).evict(current);
        verify(absenceReports).evict(77);
        verify(ai, never()).ensureDailyLimit();
        verify(publisher).publishForecast(anyString(), anyString(), anyString(), any());
    }

    @Test
    void reanalyzeRejectsAMatchThatHasJustClosed() {
        when(matches.getMatch(77)).thenReturn(Optional.of(match("FT", NOW.minusHours(2), 90)));

        assertThatThrownBy(() -> service.reanalyze(match("2H", NOW.minusHours(2), 50), "admin")).isInstanceOf(ForecastException.class);
        verify(ai, never()).complete(anyInt(), anyString(), anyString(), anyString(), anyBoolean());
    }

    @Test
    void preMatchRefreshUsesAllInputsAndKeepsThePreviousForecast() {
        MatchSummary match = match("NS", NOW.plusMinutes(40), null);
        Map<String, Object> earlier = Map.of("generatedAt", "2026-12-20T00:10:00+03:00", "outcomes", Map.of("home", 40, "draw", 30, "away", 30),
            "secondHalf", Map.of("goalYes", 70), "market", Map.of("bookmakers", 8, "marketWeightPercent", 50, "lines",
                List.of(Map.of("key", "home", "model", 40, "market", 45, "blended", 43, "averageOdd", 2.10))));
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.of(earlier));
        when(data.standings(any())).thenReturn(standings());
        when(data.lineups(77)).thenReturn(List.of(new TeamLineup("Galatasaray", null, List.of(new LineupPlayer("M. Icardi", null, null, 9, null)),
            TeamLineup.OFFICIAL, null, List.of(new LineupPlayer("F. Muslera", null, null, 1, null)))));
        when(data.marketOdds(77)).thenReturn(new MarketOdds(8, new MarketPrice(0.5, 1.95), new MarketPrice(0.27, 3.4), new MarketPrice(0.23, 4.0),
            null, null, null, null, null));
        when(data.playerSeasonStats(645, 2026)).thenReturn(List.of(new PlayerSeasonStats(9, "Mauro Icardi", 16, 15, 1300, 12, 3, 7.3, 1, 1, 1)));
        when(data.playerSeasonStats(611, 2026)).thenThrow(new IllegalStateException("quota"));
        when(coaches.resolve(any(), any())).thenReturn(new MatchCoaches("Okan Buruk", null));
        when(weather.get(any())).thenReturn(new MatchWeather("Istanbul", 6, 5.2, 28, 45.0, 63, List.of(MatchWeather.HEAVY_RAIN)));
        when(refereeRecords.load(any(), any())).thenReturn(null);
        when(absenceReports.get(any())).thenReturn(new AbsenceReport(AbsenceReport.READY,
            List.of(new TeamAbsence("Galatasaray", "Mauro Icardi", TeamAbsence.INJURED, new LocalizedText("Diz", "Knee"), 9, null, null, null)),
            List.of(), NOW, null, null, null, null, null));
        when(ai.complete(eq(77), eq("Forecast"), anyString(), anyString(), eq(false))).thenReturn(new AiCompletion(AI_JSON, 1000, 300));

        Map<String, Object> result = service.regenerate(match, ForecastService.PRE_MATCH);

        verify(data).evictMarketOdds(77);
        ArgumentCaptor<String> prompt = ArgumentCaptor.forClass(String.class);
        verify(ai).complete(eq(77), eq("Forecast"), anyString(), prompt.capture(), eq(false));
        assertThat(prompt.getValue()).contains("Hava (başlama saatinde): 6 °C, yağış 5,2 mm/sa, rüzgâr 28 km/sa (hamle 45); zorlu koşul: yoğun yağmur.",
            "Veriye dayalı gol beklentisi", "En fazla %20 sapabilir.", "- Galatasaray: açıklanan eksik yok", "  Yedekler: F. Muslera");
        assertThat(result).containsEntry("version", "v3+base").containsEntry("secondHalf", Map.of("goalYes", 70))
            .containsEntry("lineupsAfterForecast", false)
            .containsEntry("previous", Map.of("generatedAt", "2026-12-20T00:10:00+03:00", "outcomes", Map.of("home", 40, "draw", 30, "away", 30)));
        assertThat((Map<?, ?>) result.get("coaches")).extracting("home").isEqualTo("Okan Buruk");
        assertThat((Map<?, ?>) result.get("weather")).extracting("severe").isEqualTo(true);
        assertThat((List<?>) ((Map<?, ?>) result.get("market")).get("movement")).singleElement().extracting("key", "from", "to")
            .containsExactly("home", 2.1, 1.95);
        assertThat(((Map<?, ?>) result.get("absences")).get("form").toString()).contains("topScorer");

        ArgumentCaptor<ForecastRequestInfo> request = ArgumentCaptor.forClass(ForecastRequestInfo.class);
        verify(publisher).publishForecast(anyString(), anyString(), anyString(), request.capture());
        assertThat(request.getValue().kind()).isEqualTo("Refresh");
    }

    private static LeagueStandings standings() {
        VenueRecord venue = new VenueRecord(10, 15, 12);
        StandingRow home = new StandingRow(1, 645, "Galatasaray", null, 20, 14, 3, 3, 40, 15, 25, 45, null, null, null, null, null, null, venue, venue);
        StandingRow away = new StandingRow(2, 611, "Fenerbahce", null, 20, 13, 3, 4, 38, 18, 20, 42, null, null, null, null, null, null, venue, venue);

        return new LeagueStandings("Süper Lig", null, List.of(home, away), false);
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

    /**
     * Lig maçları varsa beklenti sezon verisinden gelir: isteme yazılır, modelin değeri ona bağlanır.
     */
    @Test
    void seasonRatingsAnchorTheForecastAndNotesReachThePrompt() {
        MatchSummary match = match("NS", NOW.plusHours(3), null);
        // Ev sahibi (645) her maçını 3-0 kazanır, deplasman takımı (611) her maçını 1-3 kaybeder.
        when(data.seasonFixtures(203, 2026)).thenReturn(IntStream.rangeClosed(1, 24).mapToObj(i -> i % 2 == 0
            ? new RefereeFixture(i, NOW.minusDays(i * 4L), null, 645, "Galatasaray", 3, "C", 3, 0)
            : new RefereeFixture(i, NOW.minusDays(i * 4L), null, 4, "D", 611, "Fenerbahce", 3, 1)).toList());
        when(data.recentMatches(611)).thenReturn(IntStream.rangeClosed(1, 3).mapToObj(i ->
            new TeamRecentMatch(NOW.minusDays(i * 5L), "Süper Lig", "L", i, "X", true, 0, 1, "Trabzon", null)).toList());
        when(distances.distanceKm("Trabzon", "Istanbul")).thenReturn(910.0);
        when(data.coachRecord(645)).thenReturn(new Coaches.CoachRecord("Yeni Hoca", LocalDate.of(2026, 12, 10), List.of()));
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.empty());
        when(absenceReports.get(any())).thenReturn(new AbsenceReport(AbsenceReport.READY, List.of(), List.of(), NOW, null, null, null, null, null));
        when(ai.complete(eq(77), eq("Forecast"), anyString(), anyString(), eq(false))).thenReturn(new AiCompletion(AI_JSON, 1000, 300));

        Map<String, Object> result = service.forecast(match, "azat");

        ArgumentCaptor<String> prompt = ArgumentCaptor.forClass(String.class);
        verify(ai).complete(eq(77), eq("Forecast"), anyString(), prompt.capture(), eq(false));
        assertThat(prompt.getValue()).contains("Veriye dayalı gol beklentisi (son iki sezonun maçları", "Ek bilgiler:",
            "- Yeni teknik direktör: Galatasaray Yeni Hoca (10 gündür görevde).", "- Seyahat: Fenerbahce yaklaşık 900 km yol geliyor.");
        assertThat(result).containsEntry("version", "v3+base");
        assertThat(((Number) ((Map<?, ?>) ((List<?>) result.get("stats")).get(0)).get("expected")).doubleValue()).isGreaterThan(1.6);
    }

    /**
     * Yeniden araştırmada kanal bulunamazsa önceki tahmindeki kanal korunur; bulunursa yenisi yazılır.
     */
    @ParameterizedTest
    @CsvSource(nullValues = "null", value = {"null,TRT Spor", "S Sport,S Sport"})
    void knownBroadcasterIsKeptWhenNewResearchMissesIt(String found, String expected) {
        when(cache.get(anyString(), eq(Map.class))).thenReturn(Optional.empty());
        when(reader.saved(77)).thenReturn(Optional.of(Map.of("absences", Map.of("state", "Ready", "broadcast", "TRT Spor"))));
        when(absenceReports.get(any())).thenReturn(new AbsenceReport(AbsenceReport.READY, List.of(), List.of(), NOW, null, null, null, found, null));
        when(ai.complete(eq(77), eq("Forecast"), anyString(), anyString(), eq(false))).thenReturn(new AiCompletion(AI_JSON, 1000, 300));

        Map<String, Object> result = service.regenerate(match("NS", NOW.plusMinutes(40), null), ForecastService.PRE_MATCH);

        assertThat((Map<?, ?>) result.get("absences")).extracting("broadcast").isEqualTo(expected);
    }
}
