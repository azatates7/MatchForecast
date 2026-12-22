package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.anyList;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Duration;
import java.util.Arrays;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.matches.MatchOverrideStore;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.FeaturedOutcome;
import com.matchforecast.backendv2.models.common.forecast.FeaturedPick;
import org.junit.jupiter.api.Test;
import org.mockito.ArgumentCaptor;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.ValueOperations;
import tools.jackson.databind.json.JsonMapper;

/**
 * Ana sayfa öne çıkan maç kartları (v1'deki GetFeatured ve FeaturedImportanceTests).
 */
class FeaturedOutcomesTest {

    private final StringRedisTemplate redis = mock(StringRedisTemplate.class);
    @SuppressWarnings("unchecked")
    private final ValueOperations<String, String> values = mock(ValueOperations.class);
    private final MatchOverrideStore overrides = mock(MatchOverrideStore.class);
    private final FeaturedOutcomes featured = new FeaturedOutcomes(redis, JsonMapper.builder().build(), overrides, "MatchForecast:");

    private static Map<String, Object> forecast(String country, String league, Integer interest, String broadcast) {
        Map<String, Object> absences = new HashMap<>();
        absences.put("globalInterest", interest);
        absences.put("broadcast", broadcast);

        return Map.of("match", Map.of("country", country, "league", league), "outcomes", Map.of("home", 48, "draw", 27, "away", 25),
            "absences", absences);
    }

    @Test
    void importanceFollowsGlobalInterestThenLeague() {
        assertThat(FeaturedImportance.score("England", "Premier League", 85)).isEqualTo(185);
        assertThat(FeaturedImportance.score("Turkey", "Süper Lig", 5)).isEqualTo(105);
        // Premier League PopularLeagues'te 5. sırada: 30 - 2 × 5 = 20.
        assertThat(FeaturedImportance.score("England", "Premier League", null)).isEqualTo(20);
        assertThat(FeaturedImportance.score("Armenia", "Premier League", null)).isZero();
        assertThat(FeaturedImportance.score("Turkey", "Süper Lig", 140)).isEqualTo(200);
    }

    @Test
    void popularTeamMatchesComeFirstAndListIsCapped() {
        List<Integer> ids = IntStream.rangeClosed(1, 70).boxed().toList();

        List<Integer> top = FeaturedOutcomes.top(ids, Set.of(65, 3));

        assertThat(top).hasSize(FeaturedOutcomes.MAX_FEATURED).startsWith(3, 65, 1, 2, 4);
    }

    @Test
    void missingSummaryIsBuiltFromStoredForecastAndCached() {
        when(redis.opsForValue()).thenReturn(values);
        // Önbellek sırası kartların sırasıyla aynı: önce popüler takımın maçı (2).
        when(values.multiGet(anyList())).thenReturn(Arrays.asList(null,
            "{\"FixtureId\":1,\"Home\":50,\"Draw\":30,\"Away\":20,\"Broadcast\":\"Bein Sports, beIN SPORTS 2\",\"Importance\":120,\"Popular\":false,"
                + "\"WithLineups\":true,\"TopPick\":{\"Label\":{\"Tr\":\"MS 1\",\"En\":\"Home win\"},\"Confidence\":61},\"LikelyScore\":\"2-1\"}",
            null));
        when(overrides.broadcasts()).thenReturn(Map.of(2, "trt spor"));

        List<FeaturedOutcome> outcomes = featured.forPicked(List.of(1, 2, 3), Set.of(2),
            id -> id == 2 ? Optional.of(forecast("England", "Premier League", 85, "S Sport")) : Optional.empty());

        // 2 popüler takımın maçı: önce; elle girilen kanal araştırmanınkinin yerine geçer. 3'ün tahmini yok: kart yok.
        assertThat(outcomes).containsExactly(
            new FeaturedOutcome(2, 48, 27, 25, "TRT Spor", 185, true, false, null, null),
            new FeaturedOutcome(1, 50, 30, 20, "beIN SPORTS 2", 120, false, true, new FeaturedPick(new LocalizedText("MS 1", "Home win"), 61), "2-1"));
        verify(values).set(eq("MatchForecast:featured:v1:2"), anyString(), eq(Duration.ofHours(12)));
        verify(values, never()).set(eq("MatchForecast:featured:v1:3"), anyString(), eq(Duration.ofHours(12)));
    }

    @Test
    void forecastWithoutOutcomesHasNoCard() {
        assertThat(FeaturedOutcomes.fromStored(7, Map.of("match", Map.of()))).isEmpty();
    }

    @Test
    void cardCarriesTopPickLikelyScoreAndLineups() {
        Map<String, Object> forecast = new HashMap<>(Map.of("match", Map.of("country", "Italy", "league", "Serie A"),
            "outcomes", Map.of("home", 50, "draw", 28, "away", 22, "likelyScores", List.of(Map.of("home", 2, "away", 1, "probability", 11))),
            "predictions", List.of(Map.of("label", Map.of("tr", "2,5 gol üstü", "en", "Over 2.5 goals"), "confidence", 72)),
            "lineups", List.of(Map.of("kind", "Official"))));

        FeaturedOutcome outcome = FeaturedOutcomes.fromStored(7, forecast).orElseThrow();
        forecast.put("lineupsAfterForecast", true);

        assertThat(outcome.topPick()).isEqualTo(new FeaturedPick(new LocalizedText("2,5 gol üstü", "Over 2.5 goals"), 72));
        assertThat(outcome.likelyScore()).isEqualTo("2-1");
        assertThat(outcome.withLineups()).isTrue();
        // 11'ler tahminden sonra geldiyse tahmin onlarla üretilmemiştir.
        assertThat(FeaturedOutcomes.fromStored(7, forecast).orElseThrow().withLineups()).isFalse();
    }

    /**
     * Tahminsiz özet eski kayıttır: kayıttan bir kez yenilenir, yeni alanlar yazılır ve geri okunur.
     */
    @Test
    void summaryWithoutTopPickIsRefreshedFromStoredForecast() {
        when(redis.opsForValue()).thenReturn(values);
        when(values.multiGet(anyList())).thenReturn(
            Arrays.asList("{\"FixtureId\":1,\"Home\":50,\"Draw\":30,\"Away\":20,\"Importance\":120,\"Popular\":false}"));
        when(overrides.broadcasts()).thenReturn(Map.of());
        Map<String, Object> forecast = new HashMap<>(forecast("Italy", "Serie A", 20, null));
        forecast.put("predictions", List.of(Map.of("label", Map.of("tr", "MS 1", "en", "Home win"), "confidence", 61)));

        List<FeaturedOutcome> refreshed = featured.forPicked(List.of(1), Set.of(), id -> Optional.of(forecast));

        ArgumentCaptor<String> written = ArgumentCaptor.forClass(String.class);
        verify(values).set(eq("MatchForecast:featured:v1:1"), written.capture(), eq(Duration.ofHours(12)));
        assertThat(refreshed).singleElement().extracting(FeaturedOutcome::home, FeaturedOutcome::topPick)
            .containsExactly(48, new FeaturedPick(new LocalizedText("MS 1", "Home win"), 61));
        when(values.multiGet(anyList())).thenReturn(List.of(written.getValue()));
        assertThat(featured.forPicked(List.of(1), Set.of(), id -> Optional.empty())).isEqualTo(refreshed);
    }
}
