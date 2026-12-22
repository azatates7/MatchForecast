package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.times;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Duration;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.TimeUnit;

import com.matchforecast.backendv2.locks.DistributedLock;
import org.junit.jupiter.api.Test;

/**
 * Maç kilidi: v1 ile aynı anahtar; başkasındaysa beklenir, süre dolunca kilitsiz devam edilir.
 */
class ForecastLockTest {

    private static final String KEY = "forecast:lock:77";

    private final DistributedLock locks = mock(DistributedLock.class);
    private final DistributedLock.Lease free = lease(true);
    private final DistributedLock.Lease busy = lease(false);
    private final ForecastLock lock = new ForecastLock(locks, Duration.ofMillis(1), 3);

    private static DistributedLock.Lease lease(boolean acquired) {
        DistributedLock.Lease lease = mock(DistributedLock.Lease.class);
        when(lease.acquired()).thenReturn(acquired);

        return lease;
    }

    @Test
    void waitsForTheOtherApiAndReleasesItsOwnLock() {
        when(locks.acquire(eq(KEY), eq(Duration.ofMinutes(5)), eq(true))).thenReturn(busy, busy, free);

        try (ForecastLock.Held held = lock.lock(77)) {
            verify(locks, times(3)).acquire(anyString(), any(), eq(true));
            verify(locks, never()).release(anyString(), any());
        }

        verify(locks).release(KEY, free);
    }

    @Test
    void continuesWithoutTheLockWhenItStaysBusy() {
        when(locks.acquire(anyString(), any(), eq(true))).thenReturn(busy);

        lock.lock(77).close();

        verify(locks, times(4)).acquire(anyString(), any(), eq(true));
        verify(locks, never()).release(anyString(), any());
    }

    @Test
    void theGateIsFreedAfterAnError() throws Exception {
        when(locks.acquire(anyString(), any(), eq(true))).thenThrow(new IllegalStateException("x")).thenReturn(free);

        assertThatThrownBy(() -> lock.lock(77)).isInstanceOf(IllegalStateException.class);

        // Başka bir iş parçacığı kilidi alabilmeli.
        assertThat(CompletableFuture.supplyAsync(() -> {
            lock.lock(77).close();

            return true;
        }).get(5, TimeUnit.SECONDS)).isTrue();
    }
}
