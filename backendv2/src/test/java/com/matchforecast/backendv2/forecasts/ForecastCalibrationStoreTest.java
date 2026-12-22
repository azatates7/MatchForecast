package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.times;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.util.Collections;
import java.util.List;

import com.matchforecast.backendv2.accuracy.AccuracyReport.SettledPick;
import com.matchforecast.backendv2.accuracy.AccuracyService;
import com.matchforecast.backendv2.forecasts.engine.EngineSamples;
import com.matchforecast.backendv2.forecasts.engine.ForecastCalibration;
import org.junit.jupiter.api.Test;

/**
 * Kalibrasyon tablosunun kurulması, yenilenmesi ve hata durumu.
 */
class ForecastCalibrationStoreTest {

    private static final Instant NOW = Instant.parse("2026-12-20T09:00:00Z");
    private static final List<SettledPick> PICKS = Collections.nCopies(100, new SettledPick("Goals Over/Under", 74, true));

    private final AccuracyService accuracy = mock(AccuracyService.class);
    private final Clock clock = mock(Clock.class);
    private final ForecastCalibrationStore store = new ForecastCalibrationStore(accuracy, EngineSamples.options(10, 55, 98), clock);

    @Test
    void tableIsRebuiltOnlyAfterRefreshHours() {
        when(accuracy.settledPicks(60)).thenReturn(PICKS);
        when(clock.instant()).thenReturn(NOW, NOW.plus(Duration.ofHours(5)), NOW.plus(Duration.ofHours(6)));

        ForecastCalibration first = store.get();

        assertThat(first.count()).isEqualTo(1);
        assertThat(store.get()).isSameAs(first);
        assertThat(store.get()).isNotSameAs(first);
        verify(accuracy, times(2)).settledPicks(60);
    }

    @Test
    void databaseErrorMeansNoCalibrationAndIsRetried() {
        when(clock.instant()).thenReturn(NOW);
        when(accuracy.settledPicks(anyInt())).thenThrow(new IllegalStateException("db down")).thenReturn(PICKS);

        assertThat(store.get()).isSameAs(ForecastCalibration.EMPTY);
        assertThat(store.get().count()).isEqualTo(1);
    }
}
