package com.matchforecast.backendv2.ratelimit;

import java.time.Clock;
import java.time.Duration;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.script.DefaultRedisScript;
import org.springframework.stereotype.Component;

/**
 * Sabit pencereli sayaç; v1'deki RedisCacheService.IncrementWindowAsync ile aynı Lua script ve aynı anahtar biçimi ("ratelimit:" + önek + anahtar).
 * Anahtar v1 ile ortak olduğu için v1 ve v2'ye yapılan istekler aynı sayaçtan düşer; iki API'ye ayrı ayrı deneme yapılarak limit iki katına çıkarılamaz.
 * Redis'e ulaşılamazsa bellek içi sayaca düşülür (v1'deki gibi fail-open): kesinti boyunca limit yalnızca bu örnek için uygulanır, istekler engellenmez.
 */
@Component
public class RedisWindowCounter {

    /**
     * INCR + ilk artışta PEXPIRE, tek script (atomik); yeni sayaç ve pencerenin kalan süresi (ms) döner.
     */
    static final String INCREMENT_WINDOW_SCRIPT = """
        local c = redis.call('INCR', KEYS[1])
        if c == 1 then redis.call('PEXPIRE', KEYS[1], ARGV[1]) end
        return { c, redis.call('PTTL', KEYS[1]) }
        """;

    private static final int FALLBACK_MAX_ENTRIES = 10_000;
    private static final Log LOG = LogFactory.getLog(RedisWindowCounter.class);

    @SuppressWarnings("rawtypes")
    private final DefaultRedisScript<List> script = new DefaultRedisScript<>(INCREMENT_WINDOW_SCRIPT, List.class);
    private final Map<String, FallbackWindow> fallback = new ConcurrentHashMap<>();
    private final StringRedisTemplate redis;
    private final Clock clock;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param clock Saat
     */
    public RedisWindowCounter(StringRedisTemplate redis, Clock clock) {
        this.redis = redis;
        this.clock = clock;
    }

    /**
     * Sayacı 1 artırır.
     *
     * @param key Tam Redis anahtarı (ör. "ratelimit:MatchForecast:token:1.2.3.4")
     * @param window Pencere süresi
     * @return Yeni sayaç ve pencerenin kalan süresi
     */
    public Count increment(String key, Duration window) {
        try {
            List<?> result = redis.execute(script, List.of(key), String.valueOf(window.toMillis()));
            if (result != null && result.size() == 2) {
                long count = ((Number) result.get(0)).longValue();
                long ttl = ((Number) result.get(1)).longValue();

                return new Count(count, ttl > 0 ? Duration.ofMillis(ttl) : window);
            }
        } catch (DataAccessException ex) {
            LOG.warn("Redis rate limit counter failed for key " + key + "; falling back to in-process counter: " + ex.getMessage());
        }

        return incrementFallback(key, window);
    }

    /**
     * Bellek içi sabit pencere (Redis kesintisinde).
     *
     * @param key Anahtar
     * @param window Pencere süresi
     * @return Yeni sayaç ve pencerenin kalan süresi
     */
    private Count incrementFallback(String key, Duration window) {
        long now = clock.millis();
        if (fallback.size() > FALLBACK_MAX_ENTRIES) {
            fallback.values().removeIf(entry -> entry.endsAt() <= now);
        }

        FallbackWindow updated = fallback.compute(key, (k, current) -> current == null || current.endsAt() <= now
            ? new FallbackWindow(1, now + window.toMillis())
            : new FallbackWindow(current.count() + 1, current.endsAt()));

        return new Count(updated.count(), Duration.ofMillis(updated.endsAt() - now));
    }

    /**
     * Sayaç durumu.
     *
     * @param value Pencere içindeki istek sayısı (bu istek dahil)
     * @param remaining Pencerenin kalan süresi
     */
    public record Count(long value, Duration remaining) {
    }

    /**
     * Bellek içi pencere.
     *
     * @param count Sayaç
     * @param endsAt Pencerenin bittiği an (epoch ms)
     */
    private record FallbackWindow(long count, long endsAt) {
    }
}