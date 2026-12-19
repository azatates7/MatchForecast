package com.matchforecast.backendv2.cache;

import java.time.Duration;
import java.util.Optional;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Service;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * V2'nin Redis önbelleği; v1 ile aynı Redis'i kullanır ama tüm anahtarlar "MatchForecastV2:" önekiyle yazılır.
 * Neden ayrı önek ?
 * - V1 JSON'u PascalCase, v2 camelCase yazar; aynı anahtarı paylaşırlarsa birbirlerinin kaydını okuyamazlar.
 * - V1'in "Cache Temizle" işlemi "MatchForecast:*" desenini siler; "MatchForecastV2:" bu desene uymaz, v2 önbelleği etkilenmez.
 * V1'deki gibi Redis'e ulaşılamazsa hata uygulamaya çıkmaz (fail-open): okuma boş döner, yazma atlanır.
 */
@Service
public class V2Cache {

    public static final String PREFIX = "MatchForecastV2:";

    private static final Log LOG = LogFactory.getLog(V2Cache.class);

    private final StringRedisTemplate redis;
    private final JsonMapper json;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param json Uygulamanın JSON eşleyicisi (camelCase)
     */
    public V2Cache(StringRedisTemplate redis, JsonMapper json) {
        this.redis = redis;
        this.json = json;
    }

    /**
     * Önbellekten okur.
     *
     * @param key Öneksiz anahtar (ör. "forecast:v1:123")
     * @param type Değer türü
     * @param <T> Değer türü
     * @return Değer; yoksa, okunamazsa veya Redis yoksa boş
     */
    public <T> Optional<T> get(String key, Class<T> type) {
        try {
            String value = redis.opsForValue().get(PREFIX + key);

            return value == null ? Optional.empty() : Optional.of(json.readValue(value, type));
        } catch (DataAccessException | JacksonException ex) {
            LOG.warn("Cache read failed for " + key + ": " + ex.getMessage());

            return Optional.empty();
        }
    }

    /**
     * Önbelleğe süreli yazar.
     *
     * @param key Öneksiz anahtar
     * @param value Değer
     * @param ttl Saklama süresi
     */
    public void set(String key, Object value, Duration ttl) {
        try {
            redis.opsForValue().set(PREFIX + key, json.writeValueAsString(value), ttl);
        } catch (DataAccessException | JacksonException ex) {
            LOG.warn("Cache write failed for " + key + ": " + ex.getMessage());
        }
    }

    /**
     * Anahtarı siler.
     *
     * @param key Öneksiz anahtar
     */
    public void delete(String key) {
        try {
            redis.delete(PREFIX + key);
        } catch (DataAccessException ex) {
            LOG.warn("Cache delete failed for " + key + ": " + ex.getMessage());
        }
    }
}