package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.problem;

import java.time.Duration;

import com.matchforecast.backendv2.admin.CacheAdmin;
import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.ratelimit.RedisWindowCounter;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * Önbellek temizleme: DELETE /api/v2/cache (cache.clear yetkisi; Admin dahil); v1'deki /api/cache ile aynı cevap ({"deletedKeys": n}). Neyin silindiği CacheAdmin'de.
 * Tüm istemciler için ortak sınır (v1'deki CacheClear politikası): pencere içinde en fazla RateLimiting__CacheClearPermitLimit kez (varsayılan 60 dakikada 2). Sayaç v1 ile ortaktır: iki sürümden yapılan temizlemeler birlikte sayılır.
 * Yetki kontrolü sınırdan önce yapılır: yetkisiz istekler ortak kotayı tüketemez.
 */
@RestController
@RequestMapping("/api/v2/cache")
public class CacheController {

    public static final String CACHE_CLEAR = "cache.clear";

    private final CacheAdmin cache;
    private final RedisWindowCounter counter;
    private final String counterKey;
    private final int permitLimit;
    private final int windowMinutes;

    /**
     * @param deletedKeys Silinen anahtar sayısı
     */
    public record CacheClearResponse(long deletedKeys) {
    }

    /**
     * @param cache Önbellek temizleme
     * @param counter Redis sayacı
     * @param rateLimit Hız sınırı ayarları (v1'in Redis öneki)
     * @param permitLimit Pencere içinde en fazla temizleme (v1'deki RateLimiting:CacheClearPermitLimit)
     * @param windowMinutes Pencere süresi (v1'deki RateLimiting:CacheClearWindowMinutes)
     */
    public CacheController(CacheAdmin cache, RedisWindowCounter counter, RateLimitProperties rateLimit,
                           @Value("${RateLimiting__CacheClearPermitLimit:2}") int permitLimit,
                           @Value("${RateLimiting__CacheClearWindowMinutes:60}") int windowMinutes) {
        this.cache = cache;
        this.counter = counter;
        this.counterKey = "ratelimit:" + rateLimit.redisInstanceName() + "cache-clear:global";
        this.permitLimit = permitLimit;
        this.windowMinutes = windowMinutes;
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Silinen anahtar sayısı; 403, 429 sınır doldu, 503 Redis'e ulaşılamadı
     */
    @DeleteMapping
    public ResponseEntity<?> clear(@AuthenticationPrincipal Jwt jwt) {
        if (!V1JwtClaims.hasPermission(jwt, CACHE_CLEAR)) {
            return forbidden();
        }

        if (counter.increment(counterKey, Duration.ofMinutes(windowMinutes)).value() > permitLimit) {
            // Saat cinsinden bekleme mesajda verilmez; pencere uzun olduğu için genel mesaj gösterilir (v1 ile aynı).
            return problem(HttpStatus.TOO_MANY_REQUESTS, Lang.t(
                "Cache temizleme " + windowMinutes + " dakika içinde en fazla " + permitLimit + " kez yapılabilir. Daha sonra tekrar deneyin.",
                "The cache can be cleared at most " + permitLimit + " times in " + windowMinutes + " minutes. Please try again later."));
        }

        try {
            return ResponseEntity.ok(new CacheClearResponse(cache.clear()));
        } catch (IllegalStateException ex) {
            return problem(HttpStatus.SERVICE_UNAVAILABLE, Lang.t("Redis'e bağlanılamadı, önbellek temizlenemedi.",
                "Could not connect to Redis; the cache was not cleared."));
        }
    }
}