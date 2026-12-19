package com.matchforecast.backendv2.ratelimit;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyList;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.ZoneId;
import java.time.ZoneOffset;
import java.util.List;

import org.junit.jupiter.api.Test;
import org.springframework.data.redis.RedisConnectionFailureException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.script.RedisScript;

/**
 * Redis sonucunun okunmasını ve Redis kesintisinde bellek içi sayaca düşülmesini sınar.
 */
class RedisWindowCounterTest {

    private final StringRedisTemplate redis = mock(StringRedisTemplate.class);

    @Test
    @SuppressWarnings("unchecked")
    void readsCountAndRemainingFromRedis() {
        when(redis.execute(any(RedisScript.class), anyList(), any(Object[].class))).thenReturn(List.of(3L, 45_000L));

        RedisWindowCounter.Count count = new RedisWindowCounter(redis, Clock.systemUTC()).increment("k", Duration.ofSeconds(60));

        assertThat(count).isEqualTo(new RedisWindowCounter.Count(3, Duration.ofSeconds(45)));
    }

    @Test
    @SuppressWarnings("unchecked")
    void redisOutageFallsBackToInProcessWindow() {
        when(redis.execute(any(RedisScript.class), anyList(), any(Object[].class))).thenThrow(new RedisConnectionFailureException("down"));
        MutableClock clock = new MutableClock(Instant.parse("2026-12-19T12:00:00Z"));
        RedisWindowCounter counter = new RedisWindowCounter(redis, clock);

        assertThat(counter.increment("k", Duration.ofSeconds(60)).value()).isEqualTo(1);
        assertThat(counter.increment("k", Duration.ofSeconds(60)).value()).isEqualTo(2);

        clock.now = clock.now.plusSeconds(61);
        assertThat(counter.increment("k", Duration.ofSeconds(60)).value()).isEqualTo(1);
    }

    /**
     * Testte ilerletilebilen saat.
     */
    private static final class MutableClock extends Clock {

        private Instant now;

        /**
         * @param now Başlangıç anı
         */
        MutableClock(Instant now) {
            this.now = now;
        }

        @Override
        public ZoneId getZone() {
            return ZoneOffset.UTC;
        }

        @Override
        public Clock withZone(ZoneId zone) {
            return this;
        }

        @Override
        public Instant instant() {
            return now;
        }
    }
}