package com.matchforecast.backendv2.locks;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.RETURNS_DEEP_STUBS;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Duration;

import org.junit.jupiter.api.Test;
import org.springframework.dao.DataAccessResourceFailureException;
import org.springframework.data.redis.RedisConnectionFailureException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;

/**
 * Örnekler arası kilit: önce Redis (v1 öneki), Redis yoksa veritabanı, ikisi de yoksa failOpen'a göre.
 */
class DistributedLockTest {

    private static final Duration TTL = Duration.ofMinutes(5);

    private final StringRedisTemplate redis = mock(StringRedisTemplate.class, RETURNS_DEEP_STUBS);
    private final JdbcClient jdbc = mock(JdbcClient.class);
    private final DistributedLock locks = new DistributedLock(redis, jdbc, Clock.systemUTC(), "MatchForecast:");

    @Test
    void redisDecidesWhenItIsAvailable() {
        when(redis.opsForValue().setIfAbsent(eq("MatchForecast:jobs:x"), anyString(), eq(TTL))).thenReturn(true, false);

        assertThat(locks.acquire("jobs:x", TTL, false).acquired()).isTrue();
        assertThat(locks.acquire("jobs:x", TTL, true).acquired()).isFalse();
        verifyNoInteractions(jdbc);
    }

    @Test
    void withoutRedisAndDatabaseFailOpenDecides() {
        when(redis.opsForValue().setIfAbsent(anyString(), anyString(), any(Duration.class))).thenThrow(new RedisConnectionFailureException("x"));
        when(jdbc.sql(anyString())).thenThrow(new DataAccessResourceFailureException("x"));

        assertThat(locks.acquire("jobs:x", TTL, true).acquired()).isTrue();
        assertThat(locks.acquire("jobs:x", TTL, false).acquired()).isFalse();
    }
}
