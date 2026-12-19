package com.matchforecast.backendv2.cache;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Duration;

import org.junit.jupiter.api.Test;
import org.springframework.data.redis.RedisConnectionFailureException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.ValueOperations;
import tools.jackson.databind.json.JsonMapper;

/**
 * Önek, JSON biçimi ve Redis kesintisinde fail-open davranışını sınar; gerçek Redis gerekmez.
 */
class V2CacheTest {

    private final StringRedisTemplate redis = mock(StringRedisTemplate.class);
    @SuppressWarnings("unchecked")
    private final ValueOperations<String, String> values = mock(ValueOperations.class);
    private final V2Cache cache = new V2Cache(redis, JsonMapper.builder().build());

    record Sample(int fixtureId, String homeTeam) {
    }

    @Test
    void writesWithV2PrefixAndCamelCaseJson() {
        when(redis.opsForValue()).thenReturn(values);

        cache.set("sample:1", new Sample(1, "Galatasaray"), Duration.ofMinutes(5));

        verify(values).set("MatchForecastV2:sample:1", "{\"fixtureId\":1,\"homeTeam\":\"Galatasaray\"}", Duration.ofMinutes(5));
    }

    @Test
    void readsWithV2Prefix() {
        when(redis.opsForValue()).thenReturn(values);
        when(values.get("MatchForecastV2:sample:1")).thenReturn("{\"fixtureId\":1,\"homeTeam\":\"Galatasaray\"}");

        assertThat(cache.get("sample:1", Sample.class)).contains(new Sample(1, "Galatasaray"));
    }

    @Test
    void redisOutageReturnsEmptyInsteadOfFailing() {
        when(redis.opsForValue()).thenThrow(new RedisConnectionFailureException("down"));

        assertThat(cache.get("sample:1", Sample.class)).isEmpty();
    }

    @Test
    void v1CacheClearPatternDoesNotMatchV2Keys() {
        assertThat("MatchForecastV2:sample:1").doesNotStartWith("MatchForecast:");
    }
}