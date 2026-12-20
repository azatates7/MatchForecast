package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.LocalDate;
import java.time.ZoneOffset;
import java.util.List;

import org.junit.jupiter.api.Test;
import org.springframework.data.redis.core.SetOperations;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Günlük maç sınırı; Redis taklit edilir. Anahtar v1 ile aynı olmalı ki iki sürümde açılan maçlar birlikte sayılsın.
 */
class DailyMatchLimitTest {

    // 21:30 UTC = İstanbul'da ertesi gün 00:30
    private static final Clock CLOCK = Clock.fixed(Instant.parse("2026-12-19T21:30:00Z"), ZoneOffset.UTC);
    private static final String KEY = "MatchForecast:forecast:daily:42:2026-12-20";

    private final StringRedisTemplate redis = mock(StringRedisTemplate.class);
    @SuppressWarnings("unchecked")
    private final SetOperations<String, String> sets = mock(SetOperations.class);
    private final DailyMatchLimit limit = new DailyMatchLimit(redis, mock(JdbcClient.class), CLOCK, "MatchForecast:", 5);

    private static Jwt jwt(String... roles) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject("42").claim("unique_name", "azat").claim("role", List.of(roles)).build();
    }

    @Test
    void keyMatchesV1AndUsesIstanbulDay() {
        assertThat(limit.key("42", LocalDate.of(2026, 12, 20))).isEqualTo(KEY);
    }

    @Test
    void sameMatchReopensAndNewMatchNeedsQuota() {
        when(redis.opsForSet()).thenReturn(sets);
        when(sets.isMember(KEY, "7")).thenReturn(true);
        when(sets.isMember(KEY, "8")).thenReturn(false);
        when(sets.size(KEY)).thenReturn(5L);

        assertThat(limit.canOpen(jwt("User"), 7)).isTrue();
        assertThat(limit.canOpen(jwt("User"), 8)).isFalse();
    }

    @Test
    void recordAddsMatchWithTwoDayExpiry() {
        when(redis.opsForSet()).thenReturn(sets);

        limit.record(jwt("User"), 9);

        verify(sets).add(KEY, "9");
        verify(redis).expire(KEY, Duration.ofDays(2));
    }

    @Test
    void guestIsExempt() {
        assertThat(limit.isExempt(jwt("Guest"))).isTrue();
        assertThat(limit.canOpen(jwt("Guest"), 1)).isTrue();
        verifyNoInteractions(redis);
    }
}