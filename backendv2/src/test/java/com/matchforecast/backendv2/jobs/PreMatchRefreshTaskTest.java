package com.matchforecast.backendv2.jobs;

import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.RETURNS_DEEP_STUBS;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.List;
import java.util.Optional;

import com.matchforecast.backendv2.ai.AiCalls;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.favorites.FavoriteNotifications;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.locks.DistributedLock;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.referees.LineupPages;
import com.matchforecast.backendv2.referees.RefereePages;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.jdbc.core.simple.JdbcClient;

/**
 * Maç öncesi yenilemenin işareti: yalnızca iki takımın 11'i gelince konur, yenileme yapılamazsa kaldırılır.
 */
class PreMatchRefreshTaskTest {

    private static final String DONE = V1Keys.PRE_MATCH_DONE + 7;
    private static final MatchSummary MATCH = new MatchSummary(7, OffsetDateTime.parse("2026-12-24T13:00:00+03:00"), "Türkiye Kupası", "Turkey",
        "Gaziantep FK", "Balıkesirspor", "NS", null, null, null, null, null, null, null, null, null, null, null, null, 206, 2026, null);

    private final JdbcClient jdbc = mock(JdbcClient.class, RETURNS_DEEP_STUBS);
    private final MatchProvider matches = mock(MatchProvider.class);
    private final MatchDataProvider data = mock(MatchDataProvider.class);
    private final ForecastService forecasts = mock(ForecastService.class);
    private final AiCalls ai = mock(AiCalls.class);
    private final DistributedLock locks = mock(DistributedLock.class);
    private final DistributedLock.Lease done = lease();

    private static DistributedLock.Lease lease() {
        DistributedLock.Lease lease = mock(DistributedLock.Lease.class);
        when(lease.acquired()).thenReturn(true);

        return lease;
    }

    private static TeamLineup lineup(String team) {
        return new TeamLineup(team, null, List.of(), TeamLineup.OFFICIAL, null);
    }

    @BeforeEach
    void dueMatch() {
        DistributedLock.Lease running = lease();
        when(jdbc.sql(anyString()).param(anyString(), any()).param(anyString(), any()).query(Integer.class).list()).thenReturn(List.of(7));
        when(matches.getMatch(7)).thenReturn(Optional.of(MATCH));
        when(data.lineups(7)).thenReturn(List.of(lineup("Gaziantep FK"), lineup("Balıkesirspor")));
        when(locks.acquire(eq(V1Keys.PRE_MATCH_RUNNING), any(), eq(false))).thenReturn(running);
        when(locks.acquire(eq(DONE), any(), eq(false))).thenReturn(done);
    }

    private void run() {
        new PreMatchRefreshTask(jdbc, matches, data, new LineupPages(mock(RefereePages.class), data, "https://example.test/"), forecasts, ai, mock(FavoriteNotifications.class), locks, mock(JobRunStore.class),
            Clock.fixed(Instant.parse("2026-12-24T09:30:00Z"), ZoneOffset.UTC),
            new JobsProperties(false, false, false, true, false, false, false, false, false), true, 45, 2).runOnce();
    }

    @Test
    void refreshedMatchStaysMarked() {
        run();

        verify(forecasts).regenerate(MATCH, ForecastService.PRE_MATCH);
        verify(locks, never()).release(eq(DONE), any());
    }

    @Test
    void failedMatchIsUnmarkedSoTheNextScanRetries() {
        when(forecasts.regenerate(MATCH, ForecastService.PRE_MATCH)).thenThrow(new IllegalStateException("AI"));

        run();

        verify(locks).release(DONE, done);
    }

    @Test
    void dailyLimitLeavesTheMatchUnmarked() {
        when(ai.dailyLimitReached()).thenReturn(true);

        run();

        verify(forecasts, never()).regenerate(any(), anyString());
        verify(locks).release(DONE, done);
    }

    @Test
    void oneTeamsLineupIsNotEnough() {
        when(data.lineups(7)).thenReturn(List.of(lineup("Gaziantep FK")));

        run();

        verify(locks, never()).acquire(eq(DONE), any(), eq(false));
        verify(forecasts, never()).regenerate(any(), anyString());
    }
}
