package com.matchforecast.backendv2.jobs;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyInt;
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
import java.util.List;
import java.util.Set;

import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.response.admin.JobRun;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;

/**
 * Gece analizinin akışı: hazır olan atlanır, hata diğerlerini durdurmaz, günlük AI sınırında durulur, özet yazılır.
 */
class DailyForecastRunnerTest {

    // İstanbul: 19 Aralık 23:45 => hedef gün 20 Aralık
    private static final Clock CLOCK = Clock.fixed(Instant.parse("2026-12-19T20:45:00Z"), ZoneOffset.UTC);
    private static final LocalDate DAY = LocalDate.of(2026, 12, 20);

    private final MatchProvider matches = mock(MatchProvider.class);
    private final ForecastService forecasts = mock(ForecastService.class);
    private final JobRunStore runs = mock(JobRunStore.class);
    private final AiUsageStore usage = mock(AiUsageStore.class);

    private static MatchSummary superLig(int id, String kickoff) {
        return new MatchSummary(id, OffsetDateTime.parse(kickoff), "Süper Lig", "Turkey", "H" + id, "A" + id, "NS", null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null);
    }

    private DailyForecastRunner runner(int dailyCallLimit) {
        AiProperties ai = new AiProperties(8000, dailyCallLimit,
            new AiProperties.Gemini("https://example.test/", "key", "model", "low", BigDecimal.ZERO, BigDecimal.ZERO));

        return new DailyForecastRunner(matches, forecasts, runs, usage, ai, CLOCK, 30, 40);
    }

    @Test
    void readyMatchesAreSkippedAndFailuresDoNotStopTheRun() {
        when(matches.getMatches(DAY)).thenReturn(List.of(superLig(1, "2026-12-20T17:00:00+03:00"), superLig(2, "2026-12-20T19:00:00+03:00"),
            superLig(3, "2026-12-20T21:00:00+03:00")));
        when(runs.popularTeams()).thenReturn(Set.of());
        when(runs.latestPicked(DAY)).thenReturn(List.of(9));
        when(forecasts.hasMatchDayForecast(1)).thenReturn(true);
        when(forecasts.regenerate(eq(superLig(2, "2026-12-20T19:00:00+03:00")), eq("scheduler")))
            .thenThrow(new ForecastException(HttpStatus.BAD_GATEWAY, "x"));

        JobRun run = runner(0).run(false, null);

        assertThat(run.total()).isEqualTo(3);
        assertThat(run.alreadyCached()).isEqualTo(1);
        assertThat(run.generated()).isEqualTo(1);
        assertThat(run.failed()).containsExactly("H2 – A2");
        assertThat(run.fixtureIds()).containsExactly(1, 3, 9);
        verify(runs).add(JobRunStore.DAILY_FORECASTS, run);
    }

    @Test
    void shutdownLeavesTheRunUnrecorded() {
        MatchSummary first = superLig(1, "2026-12-20T17:00:00+03:00");
        when(matches.getMatches(DAY)).thenReturn(List.of(first, superLig(2, "2026-12-20T19:00:00+03:00")));
        when(runs.popularTeams()).thenReturn(Set.of());
        DailyForecastRunner runner = runner(0);
        when(forecasts.regenerate(eq(first), any())).thenAnswer(call -> {
            runner.stop();
            throw new IllegalStateException("connection closed");
        });

        assertThat(runner.run(false, null)).isNull();
        assertThat(runner.progress()).isNull();
        verify(forecasts, never()).hasMatchDayForecast(2);
        verify(runs, never()).add(any(), any());
    }

    @Test
    void forceRegeneratesAndDailyLimitStopsGeneration() {
        when(matches.getMatches(DAY)).thenReturn(List.of(superLig(1, "2026-12-20T17:00:00+03:00")));
        when(runs.popularTeams()).thenReturn(Set.of());
        when(runs.latestPicked(DAY)).thenReturn(List.of());
        when(usage.callsToday()).thenReturn(200);

        JobRun run = runner(200).run(true, "azat");

        assertThat(run.failed()).containsExactly("H1 – A1 (günlük AI sınırı)");
        assertThat(run.triggeredBy()).isEqualTo("azat");
        verify(forecasts, never()).regenerate(any(), any());
        verify(forecasts, never()).hasMatchDayForecast(anyInt());
    }
}