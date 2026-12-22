package com.matchforecast.backendv2.matches;

import java.time.Duration;
import java.util.HashMap;
import java.util.Map;

import com.matchforecast.backendv2.cache.V1Keys;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Elle girilen maç bilgisi düzeltmelerini (match_overrides; admin paneli => Maç bilgileri) okur; v1'deki MatchOverrideStore.
 * Tablo küçük olduğu için tamamı tek önbellek kaydında tutulur. Kayıt v1 ile ortaktır ("match-overrides:v1", v1 önekiyle): v1 panelinden yapılan değişiklik kaydı sildiğinde v2 de bir sonraki istekte yeni değeri görür.
 * Kayıt biçimi v1'inkiyle aynıdır ({"123":"TRT Spor"}); iki taraf da birbirinin yazdığını okuyabilir.
 * Okuma başarısız olursa (DB / Redis) boş liste döner: araştırmanın bulduğu yayıncı gösterilir (fail-open).
 */
@Component
public class MatchOverrideStore {

    private static final Log LOG = LogFactory.getLog(MatchOverrideStore.class);

    // Panelden yapılan değişiklik kaydı hemen siler; süre yalnızca başka yoldan (ör. elle SQL) yapılan değişiklik içindir.
    private static final Duration CACHE_TTL = Duration.ofMinutes(10);

    private final JdbcClient jdbc;
    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final String cacheKey;

    /**
     * @param jdbc JDBC istemcisi
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param redisInstanceName V1'in Redis öneki
     */
    public MatchOverrideStore(JdbcClient jdbc, StringRedisTemplate redis, JsonMapper json,
                              @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName) {
        this.jdbc = jdbc;
        this.redis = redis;
        this.json = json;
        this.cacheKey = redisInstanceName + V1Keys.MATCH_OVERRIDES;
    }

    /**
     * Redis'e ulaşılamazsa doğrudan veritabanından okunur (v1'deki gibi).
     *
     * @return Fikstür numarasına göre elle girilen yayıncı kanalları; okunamazsa boş
     */
    public Map<Integer, String> broadcasts() {
        try {
            String cached = readCache();
            if (cached != null) {
                return parse(cached);
            }

            Map<Integer, String> map = new HashMap<>();
            jdbc.sql("select fixture_id, broadcast from matchforecast.match_overrides where broadcast is not null and broadcast <> ''")
                .query((rs, row) -> Map.entry(rs.getInt("fixture_id"), rs.getString("broadcast")))
                .list()
                .forEach(row -> map.put(row.getKey(), row.getValue()));
            writeCache(map);

            return map;
        } catch (RuntimeException ex) {
            LOG.warn("Match overrides could not be read; detected values are used.", ex);

            return Map.of();
        }
    }

    private String readCache() {
        try {
            return redis.opsForValue().get(cacheKey);
        } catch (DataAccessException ex) {
            LOG.warn("Match overrides cache could not be read; reading the database: " + ex.getMessage());

            return null;
        }
    }

    private void writeCache(Map<Integer, String> broadcasts) {
        Map<String, String> stored = new HashMap<>();
        broadcasts.forEach((id, broadcast) -> stored.put(String.valueOf(id), broadcast));
        try {
            redis.opsForValue().set(cacheKey, json.writeValueAsString(stored), CACHE_TTL);
        } catch (DataAccessException ex) {
            LOG.warn("Match overrides could not be cached: " + ex.getMessage());
        }
    }

    /**
     * Panelden kayıt / silme sonrası önbelleği temizler (v1'deki InvalidateAsync); değişiklik bir sonraki istekte görünür. Hata yutulur (loglanır), kayıt en geç 10 dakikada yenilenir.
     */
    public void invalidate() {
        try {
            redis.delete(cacheKey);
        } catch (RuntimeException ex) {
            LOG.warn("Match overrides cache could not be removed.", ex);
        }
    }

    /**
     * @param text Önbellekteki JSON ({"123":"TRT Spor"})
     * @return Fikstür => kanal
     */
    @SuppressWarnings("unchecked")
    Map<Integer, String> parse(String text) {
        Map<Integer, String> map = new HashMap<>();
        ((Map<String, Object>) json.readValue(text, Map.class)).forEach((id, broadcast) -> {
            if (broadcast instanceof String name && !name.isEmpty()) {
                map.put(Integer.valueOf(id), name);
            }
        });

        return map;
    }
}