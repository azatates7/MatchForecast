package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyList;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.doAnswer;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.List;
import java.util.Optional;
import java.util.concurrent.atomic.AtomicReference;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.referees.RefereeRecords.RefereeFixture;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Lig maçlarının istatistikleri: çözümleme, parça parça isteme ve saklama (v1'deki SeasonRatingsTests).
 */
class SeasonStatsTest {

    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-20T12:00:00Z");
    private static final String BODY = """
        { "errors": [], "response": [
          { "fixture": { "id": 1 }, "statistics": [
            { "statistics": [ { "type": "Corner Kicks", "value": 6 }, { "type": "Yellow Cards", "value": null }, { "type": "expected_goals", "value": "1.40" } ] },
            { "statistics": [ { "type": "Corner Kicks", "value": 3 }, { "type": "Yellow Cards", "value": 2 }, { "type": "expected_goals", "value": "0.60" } ] } ] },
          { "fixture": { "id": 2 }, "statistics": [] } ] }
        """;

    private final FixtureStats.Response response = JsonMapper.builder().build().readValue(BODY, FixtureStats.Response.class);
    private final ApiFootballClient client = mock(ApiFootballClient.class);
    private final V2Cache cache = mock(V2Cache.class);
    private final AtomicReference<FixtureStats[]> stored = new AtomicReference<>();
    private final MatchDataProvider provider = new MatchDataProvider(client, cache, mock(ApiFootballProperties.class),
        Clock.fixed(NOW.toInstant(), ZoneOffset.UTC));

    @BeforeEach
    void memoryCache() {
        when(cache.get(anyString(), eq(FixtureStats[].class))).thenAnswer(call -> Optional.ofNullable(stored.get()));
        doAnswer(call -> {
            stored.set(call.getArgument(1));

            return null;
        }).when(cache).set(anyString(), any(), any());
    }

    private static RefereeFixture played(int id, int daysAgo) {
        return new RefereeFixture(id, NOW.minusDays(daysAgo), null, 1, "A", 2, "B", 1, 0);
    }

    @Test
    void sumsBothTeamsAndSkipsMatchWithoutStatistics() {
        assertThat(FixtureStats.parse(response)).containsExactly(new FixtureStats(1, 1.4, 0.6, 9, 2));
    }

    @Test
    void eachMatchIsRequestedOnceButFreshMatchIsRetried() {
        when(client.fixtureStats(anyList())).thenReturn(response);
        // 1: istatistiği var; 2: eski ve istatistiği yok (bir daha istenmez); 3: yeni bitmiş, istatistiği henüz yok.
        List<RefereeFixture> fixtures = List.of(played(1, 40), played(2, 40), played(3, 1));

        provider.seasonStats(203, 2026, fixtures);
        List<FixtureStats> stats = provider.seasonStats(203, 2026, fixtures);

        assertThat(stats).extracting(FixtureStats::fixtureId).containsExactly(1, 2);
        verify(client).fixtureStats(List.of(1, 2, 3));
        verify(client).fixtureStats(List.of(3));
    }

    @Test
    void failedChunkKeepsWhatWasAlreadyFetched() {
        List<RefereeFixture> fixtures = IntStream.rangeClosed(1, 45).mapToObj(id -> played(id, 40)).toList();
        when(client.fixtureStats(anyList())).thenReturn(response).thenThrow(new IllegalStateException("quota"));

        assertThat(provider.seasonStats(203, 2026, fixtures)).hasSize(20);
        assertThat(stored.get()).hasSize(20);
        verify(client, never()).fixtureStats(IntStream.rangeClosed(41, 45).boxed().toList());
    }
}
