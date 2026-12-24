package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.doThrow;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.ZoneOffset;

import com.matchforecast.backendv2.config.AbsencesProperties;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.mockito.ArgumentCaptor;
import org.springframework.data.redis.RedisConnectionFailureException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.ValueOperations;
import tools.jackson.databind.json.JsonMapper;

/**
 * V1 ile ortak tahmin önbelleği: anahtar, PascalCase biçim ve v1'deki süre kuralı.
 */
class ForecastCacheTest {

    // İstanbul 20 Aralık 18:00.
    private static final Clock CLOCK = Clock.fixed(Instant.parse("2026-12-20T15:00:00Z"), ZoneOffset.UTC);

    private final StringRedisTemplate redis = mock(StringRedisTemplate.class);
    @SuppressWarnings("unchecked")
    private final ValueOperations<String, String> values = mock(ValueOperations.class);
    private final ForecastCache cache = new ForecastCache(redis, JsonMapper.builder().build(), CLOCK,
        new AbsencesProperties(true, "", "low", 2, 4, 240, null, 5000, 5000, true), "MatchForecast:", 1440);

    @BeforeEach
    void redisValues() {
        when(redis.opsForValue()).thenReturn(values);
    }

    private static ForecastResult forecast(String state) {
        return ForecastSamples.read("""
            {"match":{"id":77,"kickoff":"2026-12-21T19:00:00+03:00","homeTeam":"Galatasaray","awayTeam":"Fenerbahce"},"absences":{"state":"%s"}}
            """.formatted(state));
    }

    @Test
    void writesTheV1FormatAndReadsItBack() {
        ForecastResult full = ForecastSamples.read(ForecastSamples.text(ForecastSamples.FULL));
        String key = "MatchForecast:forecast:v6:" + full.match().id();

        cache.put(full);

        ArgumentCaptor<String> json = ArgumentCaptor.forClass(String.class);
        verify(values).set(eq(key), json.capture(), any(Duration.class));
        assertThat(json.getValue()).contains("\"Match\":{\"Id\":", "\"HomeTeam\":", "\"GeneratedAt\":\"").doesNotContain("\"homeTeam\"");
        when(values.get(key)).thenReturn(json.getValue());
        assertThat(cache.get(full.match().id())).contains(full);
    }

    @ParameterizedTest
    @CsvSource({"Pending,360", "Preliminary,240", "Ready,240", "Unavailable,1440"})
    void lifetimeFollowsTheAbsenceReport(String state, long minutes) {
        assertThat(cache.ttl(forecast(state))).isEqualTo(Duration.ofMinutes(minutes));
    }

    @Test
    void secondHalfKeepsTheFullLifetime() {
        cache.putSecondHalf(forecast("Ready"));

        verify(values).set(eq("MatchForecast:forecast:v6:77"), anyString(), eq(Duration.ofMinutes(1440)));
    }

    @Test
    void redisErrorsAndBrokenRecordsCountAsMissing() {
        when(values.get(anyString())).thenReturn("{broken").thenThrow(new RedisConnectionFailureException("x"));
        doThrow(new RedisConnectionFailureException("x")).when(values).set(anyString(), anyString(), any(Duration.class));

        assertThat(cache.get(77)).isEmpty();
        assertThat(cache.get(77)).isEmpty();
        cache.put(forecast("Ready"));
    }
}
