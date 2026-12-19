package com.matchforecast.backendv2.settings;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.Map;

import org.junit.jupiter.api.Test;

/**
 * V1'in Npgsql bağlantı dizesinin JDBC ayarlarına çevrilmesini sınar.
 */
class V1ConnectionStringsTest {

    @Test
    void convertsSupabaseConnectionString() {
        Map<String, Object> properties = V1ConnectionStrings.toDataSourceProperties(
            "Host=db.example.supabase.co;Port=5432;Database=postgres;Username=postgres.abc;Password=p@ss=word;SSL Mode=Require;Maximum Pool Size=10");

        assertThat(properties)
            .containsEntry("spring.datasource.url", "jdbc:postgresql://db.example.supabase.co:5432/postgres?sslmode=require")
            .containsEntry("spring.datasource.username", "postgres.abc")
            .containsEntry("spring.datasource.password", "p@ss=word");
    }

    @Test
    void transactionPoolerDisablesPreparedStatementCache() {
        Map<String, Object> properties = V1ConnectionStrings.toDataSourceProperties(
            "Host=pooler.supabase.com;Port=6543;Database=postgres;User Id=u;Password=p");

        assertThat(properties).containsEntry("spring.datasource.url", "jdbc:postgresql://pooler.supabase.com:6543/postgres?prepareThreshold=0");
    }

    @Test
    void convertsStackExchangeRedisConnectionString() {
        assertThat(V1ConnectionStrings.toRedisProperties("redis:6379"))
            .containsEntry("spring.data.redis.host", "redis")
            .containsEntry("spring.data.redis.port", "6379")
            .doesNotContainKey("spring.data.redis.password");

        assertThat(V1ConnectionStrings.toRedisProperties("cache.example.com:6380,password=secret,ssl=True,abortConnect=false"))
            .containsEntry("spring.data.redis.host", "cache.example.com")
            .containsEntry("spring.data.redis.port", "6380")
            .containsEntry("spring.data.redis.password", "secret")
            .containsEntry("spring.data.redis.ssl.enabled", "true");
    }
}