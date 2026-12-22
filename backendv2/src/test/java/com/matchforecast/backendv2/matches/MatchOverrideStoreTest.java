package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.RETURNS_DEEP_STUBS;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;
import org.springframework.data.redis.RedisConnectionFailureException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.RowMapper;
import org.springframework.jdbc.core.simple.JdbcClient;
import tools.jackson.databind.json.JsonMapper;

/**
 * Redis kapalıyken elle girilen yayıncılar kaybolmamalı; v1'deki gibi veritabanından okunur.
 */
class MatchOverrideStoreTest {

    @Test
    @SuppressWarnings("unchecked")
    void broadcastsComeFromTheDatabase() {
        StringRedisTemplate redis = mock(StringRedisTemplate.class);
        JdbcClient jdbc = mock(JdbcClient.class, RETURNS_DEEP_STUBS);
        when(redis.opsForValue()).thenThrow(new RedisConnectionFailureException("x"));
        when(jdbc.sql(anyString()).query(any(RowMapper.class)).list()).thenReturn(List.of(Map.entry(77, "TRT Spor")));

        assertThat(new MatchOverrideStore(jdbc, redis, JsonMapper.builder().build(), "MatchForecast:").broadcasts()).containsEntry(77, "TRT Spor");
    }
}
