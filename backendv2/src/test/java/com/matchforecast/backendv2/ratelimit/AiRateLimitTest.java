package com.matchforecast.backendv2.ratelimit;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.time.Duration;
import java.util.List;

import com.matchforecast.backendv2.config.RateLimitProperties;
import org.junit.jupiter.api.Test;
import org.springframework.mock.web.MockHttpServletRequest;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * AI uçlarının hız sınırı; sayaç anahtarı v1'deki "ai" policy ile aynı olmalı.
 */
class AiRateLimitTest {

    private final RedisWindowCounter counter = mock(RedisWindowCounter.class);
    private final AiRateLimit limit = new AiRateLimit(counter, new RateLimitProperties(10, 60, true, "MatchForecast:"), 30, 10, 15, 10);

    private static Jwt jwt(String role) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject("42").claim("role", List.of(role)).build();
    }

    @Test
    void userIsCountedBySubject() {
        when(counter.increment(eq("ratelimit:MatchForecast:ai:user:42"), eq(Duration.ofMinutes(10))))
            .thenReturn(new RedisWindowCounter.Count(30, Duration.ofMinutes(4)));

        assertThat(limit.check(jwt("User"), new MockHttpServletRequest())).isEmpty();
    }

    @Test
    void questionsHaveTheirOwnCounter() {
        when(counter.increment(eq("ratelimit:MatchForecast:ask:user:42"), eq(Duration.ofMinutes(10))))
            .thenReturn(new RedisWindowCounter.Count(16, Duration.ofSeconds(30)));

        assertThat(limit.checkAsk(jwt("User"), new MockHttpServletRequest())).hasValue(30);
    }

    @Test
    void guestIsCountedByIpAndGetsRetryAfter() {
        MockHttpServletRequest request = new MockHttpServletRequest();
        request.addHeader("CF-Connecting-IP", "203.0.113.7");
        when(counter.increment(eq("ratelimit:MatchForecast:ai:ip:203.0.113.7"), eq(Duration.ofMinutes(10))))
            .thenReturn(new RedisWindowCounter.Count(31, Duration.ofMillis(89_100)));

        assertThat(limit.check(jwt("Guest"), request)).hasValue(90);
    }
}