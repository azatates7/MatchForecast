package com.matchforecast.backendv2.ask;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyBoolean;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.doAnswer;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Instant;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.matchforecast.backendv2.ai.AiCalls;
import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.AskProperties;
import com.matchforecast.backendv2.fixtures.FixtureCalendarStore;
import com.matchforecast.backendv2.forecasts.DailyMatchLimit;
import com.matchforecast.backendv2.forecasts.ForecastLiveDetails;
import com.matchforecast.backendv2.forecasts.ForecastReader;
import com.matchforecast.backendv2.forecasts.ForecastSamples;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.matches.ApiFootballException;
import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.FixtureCalendar;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.request.AskRequest;
import com.matchforecast.backendv2.models.response.ask.AskResponse;
import com.matchforecast.backendv2.models.response.ask.AskSource;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.springframework.http.HttpStatus;
import org.springframework.security.oauth2.jwt.Jwt;
import tools.jackson.databind.json.JsonMapper;

/**
 * "Bana Sor": önce önbellek, yoksa veritabanı, o da yoksa takımların geçmiş maçları; kayıt yoksa AI çağrılmaz (v1'deki AskTests).
 */
class AskServiceTest {

    private static final int TODAY_ID = 501;
    private static final int ARSENAL_ID = 502;
    private static final LocalDate DAY = LocalDate.of(2026, 12, 22);
    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-22T23:59:00+03:00");
    private static final MatchSummary TODAY = match(TODAY_ID, KICKOFF, "Trabzonspor", "Başakşehir");
    private static final MatchSummary ARSENAL = match(ARSENAL_ID, KICKOFF, "Premier League", "England", "Arsenal", "Chelsea", "NS");

    private final JsonMapper json = JsonMapper.builder().build();
    private final MatchProvider matches = mock(MatchProvider.class);
    private final FixtureCalendarStore calendar = mock(FixtureCalendarStore.class);
    private final ForecastService forecasts = mock(ForecastService.class);
    private final ForecastReader reader = mock(ForecastReader.class);
    private final ForecastLiveDetails liveDetails = mock(ForecastLiveDetails.class);
    private final DailyMatchLimit dailyLimit = mock(DailyMatchLimit.class);
    private final AiCalls ai = mock(AiCalls.class);
    private final AiUsageStore usage = mock(AiUsageStore.class);
    private final V2Cache cache = mock(V2Cache.class);
    private final MemoryStore store = new MemoryStore();
    private final Set<Integer> cachedIds = new HashSet<>();
    private final List<String> prompts = new ArrayList<>();
    private AskService service;

    /**
     * Kayıtlı tahminler bellekte; süzme ve sıralama AskStore'daki sorgularla aynı.
     */
    private static final class MemoryStore extends AskStore {

        private final Map<Integer, AskForecast> forecasts = new HashMap<>();
        private final Map<Integer, int[]> results = new HashMap<>();

        MemoryStore() {
            super(null, null);
        }

        private Stream<MatchSummary> newestFirst() {
            return forecasts.values().stream().map(AskForecast::match).sorted(Comparator.comparing(MatchSummary::kickoff).reversed());
        }

        @Override
        public List<SavedMatch> savedMatches(OffsetDateTime from, OffsetDateTime to, GuestLeague league) {
            return newestFirst()
                .filter(match -> !match.kickoff().isBefore(from) && (to == null || match.kickoff().isBefore(to)))
                .filter(match -> league == null || league.contains(match))
                .map(match -> new SavedMatch(match.id(), match.homeTeam(), match.awayTeam(), match.kickoff()))
                .toList();
        }

        @Override
        public List<PastMatch> pastMatches(List<String> teams, int exceptFixtureId, OffsetDateTime before, int limit) {
            return newestFirst()
                .filter(match -> teams.contains(match.homeTeam()) || teams.contains(match.awayTeam()))
                .filter(match -> match.kickoff().isBefore(before) && match.id() != exceptFixtureId)
                .limit(limit)
                .map(match -> {
                    int[] result = results.get(match.id());

                    return new PastMatch(match.id(), forecasts.get(match.id()), result == null ? null : result[0], result == null ? null : result[1]);
                })
                .toList();
        }

        @Override
        public Set<Integer> analyzedIds(List<Integer> fixtureIds) {
            return fixtureIds.stream().filter(forecasts::containsKey).collect(Collectors.toSet());
        }
    }

    private static MatchSummary match(int id, OffsetDateTime kickoff, String home, String away) {
        return match(id, kickoff, "Süper Lig", "Turkey", home, away, "NS");
    }

    private static MatchSummary match(int id, OffsetDateTime kickoff, String league, String country, String home, String away, String status) {
        return new MatchSummary(id, kickoff, league, country, home, away, status, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
    }

    private static Jwt jwt(String role) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject("1").claim("role", List.of(role)).build();
    }

    @BeforeEach
    void setUp() {
        Map<String, Object> answers = new HashMap<>();
        when(cache.get(anyString(), eq(String.class))).thenAnswer(call -> Optional.ofNullable((String) answers.get(call.<String>getArgument(0))));
        doAnswer(call -> answers.put(call.getArgument(0), call.getArgument(1))).when(cache).set(anyString(), any(), any());
        when(matches.getMatches(any())).thenReturn(List.of());
        when(matches.getMatches(DAY)).thenReturn(List.of(TODAY, ARSENAL));
        when(matches.getMatchesWithCarryOver(DAY)).thenReturn(List.of(TODAY, ARSENAL));
        when(matches.getMatch(TODAY_ID)).thenReturn(Optional.of(TODAY));
        when(calendar.read()).thenReturn(Optional.empty());
        when(reader.cachedIds(any())).thenAnswer(call -> call.<List<Integer>>getArgument(0).stream().filter(cachedIds::contains).toList());
        when(forecasts.stored(anyInt())).thenAnswer(call -> Optional.ofNullable(store.forecasts.get(call.<Integer>getArgument(0)))
            .map(forecast -> ForecastSamples.read(json.writeValueAsString(forecast))));
        when(dailyLimit.isExempt(any())).thenReturn(true);
        when(dailyLimit.limit()).thenReturn(5);
        when(ai.complete(anyInt(), anyString(), anyString(), anyString(), anyBoolean(), anyString())).thenAnswer(call -> {
            prompts.add(call.getArgument(3));

            return new AiCompletion("{\"answer\":\"Trabzonspor önde.\"}", 10, 5);
        });
        service = service(new AskProperties(true, 300, 30, "minimal"));
    }

    private AskService service(AskProperties properties) {
        return new AskService(store, cache, matches, calendar, forecasts, reader, liveDetails, dailyLimit, ai, usage, properties, json,
            Clock.fixed(Instant.parse("2026-12-22T09:00:00Z"), MatchProvider.ISTANBUL));
    }

    private void save(MatchSummary match, int home) {
        store.forecasts.put(match.id(), json.readValue("""
            {"match":%s,"summary":{"tr":"Özet","en":"Summary"},"outcomes":{"home":%d,"draw":25,"away":%d,"bttsYes":50},"stats":[],"predictions":[]}
            """.formatted(json.writeValueAsString(match), home, 75 - home), AskForecast.class));
    }

    private void saveCalendar(MatchSummary... saved) {
        when(calendar.read()).thenReturn(Optional.of(new FixtureCalendar(KICKOFF, DAY.plusDays(2), DAY.plusDays(37), List.of(), List.of(saved))));
    }

    private AskResponse ask(String question) {
        return ask(question, null, null, "Admin");
    }

    private AskResponse ask(String question, Integer fixtureId, String team, String role) {
        return service.ask(new AskRequest(question, fixtureId, team), jwt(role), GuestLeague.HOME);
    }

    private static List<Integer> ids(AskResponse answer) {
        return answer.sources().stream().map(AskSource::fixtureId).toList();
    }

    private static List<String> kinds(AskResponse answer) {
        return answer.sources().stream().map(AskSource::kind).toList();
    }

    @Test
    void thisMatchUsesTheCachedForecast() {
        save(TODAY, 61);
        cachedIds.add(TODAY_ID);

        AskResponse answer = ask("Bu maç ne olur ?", TODAY_ID, null, "Admin");

        assertThat(answer.answer()).isEqualTo("Trabzonspor önde.");
        assertThat(answer.sources()).containsExactly(new AskSource(AskSource.CACHE, TODAY_ID, "Trabzonspor – Başakşehir"));
        assertThat(prompts).singleElement().asString().contains("Trabzonspor %61");
        verify(liveDetails).apply(any());
        verify(ai).complete(eq(TODAY_ID), eq("Ask"), eq(AskPrompt.SYSTEM), anyString(), eq(true), eq("minimal"));
    }

    @Test
    void teamNameFallsBackToDatabaseAndTheSameQuestionIsNotAskedTwice() {
        save(TODAY, 40);

        AskResponse first = ask("Trabzon'un maçı nasıl biter ?");
        AskResponse second = ask("Trabzon'un maçı nasıl biter ?");

        assertThat(kinds(first)).containsExactly(AskSource.DATABASE);
        assertThat(second).isEqualTo(first);
        assertThat(prompts).hasSize(1);
    }

    @Test
    void pastMatchesAreAddedOnlyWhenAsked() {
        save(match(400, KICKOFF.minusDays(9), "Trabzonspor", "Göztepe"), 55);
        store.results.put(400, new int[] {2, 1});

        assertThat(kinds(ask("Trabzonspor Başakşehir maçı ne olur ?"))).containsExactly(AskSource.FIXTURE);
        assertThat(prompts.get(0)).contains("Tahmini yok").doesNotContain("sonuç 2-1");

        assertThat(kinds(ask("Trabzonspor'un son maçları nasıl bitti ?"))).containsExactly(AskSource.FIXTURE, AskSource.SIMILAR);
        assertThat(prompts.get(1)).contains("sonuç 2-1");
    }

    @Test
    void teamWithoutUpcomingMatchUsesItsSavedMatches() {
        save(match(401, KICKOFF.minusDays(20), "Göztepe", "Rizespor"), 55);

        AskResponse answer = ask("Göztepe ne yapar ?", TODAY_ID, null, "Admin");

        assertThat(kinds(answer)).containsExactly(AskSource.SIMILAR);
        assertThat(ids(answer)).containsExactly(401);
    }

    // Yakın günlerde maçı olmayan takım: geçmiş maçı değil, fikstür dosyasındaki en yakın maçı söylenir.
    @Test
    void teamPlayingLaterUsesTheFixtureCalendar() {
        save(match(401, KICKOFF.minusDays(20), "Göztepe", "Rizespor"), 55);
        saveCalendar(match(601, KICKOFF.plusDays(5), "Süper Lig", "Turkey", "Samsunspor", "Göztepe", "TBD"),
            match(602, KICKOFF.plusDays(12), "Göztepe", "Rizespor"));

        assertThat(ask("Göztepe maçı ne olur ?").sources()).containsExactly(new AskSource(AskSource.FIXTURE, 601, "Samsunspor – Göztepe"));
        assertThat(prompts.get(0)).contains("(saati henüz açıklanmadı).", "Tahmini yok");
        assertThat(ids(ask("Göztepe fikstürü nasıl ?"))).containsExactly(601, 602);
        // Geçmiş sorusu geçmişten cevaplanır.
        assertThat(ids(ask("Göztepe'nin geçen maçı nasıl bitti ?"))).containsExactly(401);
    }

    // U19 takımının maçı daha yakın olsa da A takımının sıradaki maçı söylenir.
    @Test
    void nextMatchSkipsYouthTeams() {
        saveCalendar(match(606, KICKOFF.plusDays(3), "Fenerbahce U19", "Goztepe U19"), match(607, KICKOFF.plusDays(6), "Samsunspor", "Fenerbahçe"));

        assertThat(ids(ask("Fenerbahçe nin bir sonraki maçı ne zaman"))).containsExactly(607);
        assertThat(ids(ask("Fenerbahçe U19 bir sonraki maçı ne zaman"))).containsExactly(606);
    }

    @Test
    void todaysMatchComesFirstAndPostponedCalendarEntryIsIgnored() {
        saveCalendar(match(603, KICKOFF.plusDays(1), "Göztepe", "Rizespor"), match(604, KICKOFF.plusDays(8), "Fenerbahçe", "Trabzonspor"));

        assertThat(ids(ask("Trabzonspor maçı ne olur ?"))).containsExactly(TODAY_ID);
        assertThat(ids(ask("Trabzonspor'un sonraki maçı ne zaman ?"))).containsExactly(TODAY_ID);
        assertThat(ids(ask("Fenerbahçe Trabzonspor maçı ne olur ?"))).containsExactly(604);
        // Yarına yazılmış ama güncel listede olmayan maç ertelenmiştir.
        assertThat(ids(ask("Göztepe maçı ne zaman ?"))).doesNotContain(603);
    }

    @Test
    void withoutAnyRecordAiIsNotCalled() {
        assertThat(ask("Hava nasıl ?").sources()).isEmpty();
        assertThat(prompts).isEmpty();
    }

    @Test
    void generalQuestionListsTheAnalyzedMatchesOfTheDay() {
        save(TODAY, 61);
        save(ARSENAL, 70);

        assertThat(ids(ask("Bugün hangi maçlar var ?"))).containsExactlyInAnyOrder(TODAY_ID, ARSENAL_ID);
        assertThat(prompts.get(0)).contains("BUGÜNÜN ANALİZİ HAZIR MAÇLARI", "1 %61", "1 %70");
        assertThat(ask("Yarın ne var ?").sources()).isEmpty();
    }

    // Misafir yalnızca kendi liginin bugünkü maçlarını sorabilir; diğer maçın tahmini isteme girmez.
    @Test
    void guestCannotReachOtherLeagues() {
        save(ARSENAL, 70);
        cachedIds.add(ARSENAL_ID);

        assertThat(ask("Arsenal maçı ne olur ?", null, null, "Guest").sources()).isEmpty();
        assertThat(prompts).isEmpty();
    }

    @Test
    void guestDoesNotSeeTheForecastOfAClosedMatch() {
        MatchSummary finished = match(TODAY_ID, KICKOFF.minusHours(12), "Süper Lig", "Turkey", "Trabzonspor", "Başakşehir", "FT");
        save(finished, 61);
        when(matches.getMatch(TODAY_ID)).thenReturn(Optional.of(finished));

        assertThat(kinds(ask("Bu maç ne olur ?", TODAY_ID, null, "Guest"))).containsExactly(AskSource.FIXTURE);
        assertThat(prompts.get(0)).contains("Tahmini yok").doesNotContain("%61");
        assertThat(kinds(ask("Bu maç ne olur ?", TODAY_ID, null, "Admin"))).containsExactly(AskSource.DATABASE);
    }

    // Selam, hâl hatır ve teşekkür: açık maç olsa da hazır cevap; AI çağrılmaz.
    @ParameterizedTest
    @CsvSource(delimiter = '|', value = {
        "Merhaba | Merhaba, nasıl yardımcı olabilirim ?",
        "Nasılsın | İyiyim, sen nasılsın ?",
        "Teşekkürler | Rica ederim, başka sorun varsa alabilirim."
    })
    void smallTalkIsAnsweredWithoutAi(String message, String expected) {
        save(TODAY, 61);

        assertThat(ask(message, TODAY_ID, null, "Admin")).isEqualTo(new AskResponse(expected, List.of()));
        assertThat(prompts).isEmpty();
    }

    // Sohbette açık maçın takımı seçildi: soru o takım için; başka takım yazılırsa seçim yok sayılır.
    @Test
    void selectedTeamFocusesTheOpenMatch() {
        save(TODAY, 61);
        save(match(402, KICKOFF.minusDays(9), "Göztepe", "Trabzonspor"), 55);
        save(match(403, KICKOFF.minusDays(9), "Rizespor", "Başakşehir"), 55);

        assertThat(ids(ask("Kimler eksik ?", TODAY_ID, "away", "Admin"))).containsExactly(TODAY_ID);
        assertThat(prompts.get(0)).contains("SORULAN TAKIM: Başakşehir");

        assertThat(ids(ask("Son maçlarda nasıl ?", TODAY_ID, "home", "Admin"))).containsExactly(TODAY_ID, 402);

        assertThat(ids(ask("Arsenal maçı ne olur ?", TODAY_ID, "home", "Admin"))).containsExactly(ARSENAL_ID);
        assertThat(prompts.get(2)).doesNotContain("SORULAN TAKIM");

        saveCalendar(match(605, KICKOFF.plusDays(8), "Fenerbahçe", "Başakşehir"));
        assertThat(ids(ask("Fikstürü nasıl ?", TODAY_ID, "away", "Admin"))).containsExactly(TODAY_ID, 605);
    }

    @Test
    void savedForecastsAreUsedWhenTheMatchListIsUnavailable() {
        save(TODAY, 61);
        when(matches.getMatchesWithCarryOver(DAY)).thenThrow(new ApiFootballException(HttpStatus.BAD_GATEWAY, "HTTP 500"));

        assertThat(kinds(ask("Trabzonspor maçı ne olur ?"))).containsExactly(AskSource.DATABASE);
    }

    @Test
    void openMatchOutsideTheCacheUsesTheDailyRight() {
        save(TODAY, 61);
        when(dailyLimit.isExempt(any())).thenReturn(false);
        when(dailyLimit.canOpen(any(), eq(TODAY_ID))).thenReturn(true, false);

        ask("Trabzonspor maçı ne olur ?", null, null, "User");
        verify(dailyLimit).record(any(), eq(TODAY_ID));

        assertThatThrownBy(() -> ask("Trabzonspor maçı ne olur ?", null, null, "User"))
            .isInstanceOfSatisfying(ForecastException.class, ex -> assertThat(ex.getStatus()).isEqualTo(HttpStatus.TOO_MANY_REQUESTS))
            .hasMessageContaining("(5/5)");
    }

    @Test
    void cachedForecastDoesNotUseTheDailyRight() {
        save(TODAY, 61);
        cachedIds.add(TODAY_ID);
        when(dailyLimit.isExempt(any())).thenReturn(false);

        ask("Trabzonspor maçı ne olur ?", null, null, "User");

        verify(dailyLimit, never()).canOpen(any(), anyInt());
        verify(dailyLimit, never()).record(any(), anyInt());
    }

    @Test
    void dailyQuestionLimitStopsNewAiCalls() {
        save(TODAY, 61);
        when(usage.askCallsToday()).thenReturn(300);

        assertThatThrownBy(() -> ask("Trabzonspor maçı ne olur ?"))
            .isInstanceOfSatisfying(ForecastException.class, ex -> assertThat(ex.getStatus()).isEqualTo(HttpStatus.TOO_MANY_REQUESTS));
        assertThat(prompts).isEmpty();
    }

    @Test
    void disabledChatReturns503() {
        service = service(new AskProperties(false, 300, 30, "minimal"));

        assertThatThrownBy(() -> ask("Merhaba"))
            .isInstanceOfSatisfying(ForecastException.class, ex -> assertThat(ex.getStatus()).isEqualTo(HttpStatus.SERVICE_UNAVAILABLE));
    }

    @Test
    void unreadableAnswerIsNotCached() {
        save(TODAY, 61);
        when(ai.complete(anyInt(), anyString(), anyString(), anyString(), anyBoolean(), anyString())).thenReturn(new AiCompletion("{\"answer\": \"yarım", 10, 5));

        assertThatThrownBy(() -> ask("Trabzonspor maçı ne olur ?"))
            .isInstanceOfSatisfying(ForecastException.class, ex -> assertThat(ex.getStatus()).isEqualTo(HttpStatus.BAD_GATEWAY));
        verify(cache, never()).set(anyString(), any(), any());
    }
}
