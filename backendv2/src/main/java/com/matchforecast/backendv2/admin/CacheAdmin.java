package com.matchforecast.backendv2.admin;

import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.cache.V2Cache;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.Cursor;
import org.springframework.data.redis.core.ScanOptions;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Service;

/**
 * Önbellek temizleme (v1'deki RedisCacheService.ClearAsync'in v2 karşılığı).
 * Silinenler: v2'nin kendi kayıtları ("MatchForecastV2:*": maç listeleri, oranlar, tahminler...) ve v2'nin v1 önekiyle yazdığı ortak kayıtlar (ana sayfa kart özetleri "featured:v1:*", elle girilen yayıncılar "match-overrides:v1").
 * V1'in kendi kayıtlarına (oturum, kota, v1 tahmin önbelleği) dokunulmaz; onları v1'in "Cache temizle"si siler. Hız sınırı sayaçları ayrı önekte ("ratelimit:") olduğu için sıfırlanmaz.
 * KEYS yerine SCAN kullanılır: Redis'i bloklamaz.
 */
@Service
public class CacheAdmin {

    private static final Log LOG = LogFactory.getLog(CacheAdmin.class);
    private static final int SCAN_PAGE_SIZE = 500;

    private final StringRedisTemplate redis;
    private final List<String> patterns;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param redisInstanceName V1'in Redis öneki
     */
    public CacheAdmin(StringRedisTemplate redis, @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName) {
        this.redis = redis;
        this.patterns = List.of(V2Cache.PREFIX + "*", redisInstanceName + V1Keys.FEATURED_OUTCOME + "*",
            redisInstanceName + V1Keys.MATCH_OVERRIDES);
    }

    /**
     * @return Silinen anahtar sayısı
     * @throws IllegalStateException Redis'e ulaşılamazsa (önbellek temizlenemedi)
     */
    public long clear() {
        try {
            long deleted = 0;
            for (String pattern : patterns) {
                deleted += clear(pattern);
            }

            LOG.info("Cache cleared: " + deleted + " keys deleted.");

            return deleted;
        } catch (DataAccessException ex) {
            LOG.error("Cache clear failed.", ex);
            throw new IllegalStateException("Redis is not reachable; the cache was not cleared.", ex);
        }
    }

    private long clear(String pattern) {
        long deleted = 0;
        List<String> batch = new ArrayList<>(SCAN_PAGE_SIZE);
        try (Cursor<String> keys = redis.scan(ScanOptions.scanOptions().match(pattern).count(SCAN_PAGE_SIZE).build())) {
            while (keys.hasNext()) {
                batch.add(keys.next());
                if (batch.size() >= SCAN_PAGE_SIZE) {
                    deleted += delete(batch);
                }
            }
        }

        return deleted + delete(batch);
    }

    private long delete(List<String> batch) {
        if (batch.isEmpty()) {
            return 0;
        }

        Long count = redis.delete(new ArrayList<>(batch));
        batch.clear();

        return count == null ? 0 : count;
    }
}