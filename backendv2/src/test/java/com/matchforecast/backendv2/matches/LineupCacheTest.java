package com.matchforecast.backendv2.matches;

import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Duration;
import java.util.List;
import java.util.Optional;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;

/**
 * Resmi 11'in önbellek süresi: iki takımınki de gelmeden cevap uzun saklanmaz (v1'deki LoadLineupsAsync ile aynı kural).
 */
class LineupCacheTest {

    private static MatchDataParsers.LineupItem team(int id) {
        List<MatchDataParsers.XiEntry> players = IntStream.rangeClosed(1, 11)
            .mapToObj(i -> new MatchDataParsers.XiEntry(new MatchDataParsers.XiPlayer(id * 100 + i, "Oyuncu " + i, i, "M"))).toList();

        return new MatchDataParsers.LineupItem(new MatchDataParsers.NamedRef(id, "Takım " + id, null), null, "4-4-2", players, null);
    }

    @ParameterizedTest
    @CsvSource({ "0, 5", "1, 5", "2, 360" })
    void incompleteLineupsAreAskedAgainSoon(int teams, long minutes) {
        ApiFootballClient client = mock(ApiFootballClient.class);
        V2Cache cache = mock(V2Cache.class);
        when(cache.get("lineups:v2:7", TeamLineup[].class)).thenReturn(Optional.empty());
        when(client.lineups(7)).thenReturn(new MatchDataParsers.LineupsResponse(null, IntStream.rangeClosed(1, teams).mapToObj(LineupCacheTest::team).toList()));

        new MatchDataProvider(client, cache, mock(ApiFootballProperties.class), Clock.systemUTC()).lineups(7);

        verify(cache).set(eq("lineups:v2:7"), any(), eq(Duration.ofMinutes(minutes)));
    }
}
