package com.matchforecast.backendv2.cache;

import static org.assertj.core.api.Assertions.assertThat;
import static org.junit.jupiter.api.Assumptions.assumeTrue;

import java.io.IOException;
import java.lang.reflect.Field;
import java.nio.file.Files;
import java.nio.file.Path;

import org.junit.jupiter.api.Test;

/**
 * Ortak Redis anahtarları v1'in CacheKeys.cs dosyasındakilerle aynı olmalı; v1'de sürüm artırılıp burada unutulursa test düşer.
 */
class V1KeysTest {

    private static final Path CACHE_KEYS = Path.of("..", "backend", "MatchForecast.Infrastructure", "Redis", "CacheKeys.cs");

    @Test
    void everySharedKeyExistsInV1() throws IOException, IllegalAccessException {
        assumeTrue(Files.exists(CACHE_KEYS), "V1 kaynağı yok (yalnızca backendv2 klasörü derleniyor)");
        String v1 = Files.readString(CACHE_KEYS);

        for (Field field : V1Keys.class.getFields()) {
            String key = (String) field.get(null);
            // Değer eklenen anahtar v1'de $"forecast:v6:{fixtureId}", sabit anahtar "home:accuracy:v5" biçimindedir.
            assertThat(v1).as(field.getName()).contains(key.endsWith(":") ? "$\"" + key + "{" : "\"" + key + "\"");
        }
    }
}
