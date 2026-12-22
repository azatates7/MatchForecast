package com.matchforecast.backendv2.ratelimit;

import java.time.Duration;
import java.util.OptionalLong;

import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.matches.MatchAccess;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.stereotype.Component;

/**
 * AI çağırabilen uçlara hız sınırı; v1'deki "ai" policy ile aynı kural ve aynı sayaç (v1 ve v2'deki istekler birlikte sayılır).
 * Varsayılan: 10 dakikada 30 istek (RateLimiting__AiPermitLimit, RateLimiting__AiWindowMinutes).
 * "Bana Sor" kendi sınırıyla, v1'deki "ask" policy gibi ayrı sayılır: 10 dakikada 15 soru (RateLimiting__AskPermitLimit, RateLimiting__AskWindowMinutes).
 * Kullanıcı başına sayılır; misafirlerin hepsi aynı hesabı kullandığı için misafir IP'ye göre sayılır.
 */
@Component
public class AiRateLimit {

    private final RedisWindowCounter counter;
    private final RateLimitProperties properties;
    private final int permitLimit;
    private final Duration window;
    private final int askPermitLimit;
    private final Duration askWindow;

    /**
     * @param counter Sayaç
     * @param properties Ortak hız sınırı ayarları (Redis öneki, Cloudflare)
     * @param permitLimit Pencere içindeki en fazla istek
     * @param windowMinutes Pencere süresi (dakika)
     * @param askPermitLimit Pencere içindeki en fazla soru
     * @param askWindowMinutes Soru penceresinin süresi (dakika)
     */
    public AiRateLimit(RedisWindowCounter counter, RateLimitProperties properties,
                       @Value("${matchforecast.rate-limiting.ai-permit-limit:30}") int permitLimit,
                       @Value("${matchforecast.rate-limiting.ai-window-minutes:10}") int windowMinutes,
                       @Value("${matchforecast.rate-limiting.ask-permit-limit:15}") int askPermitLimit,
                       @Value("${matchforecast.rate-limiting.ask-window-minutes:10}") int askWindowMinutes) {
        this.counter = counter;
        this.properties = properties;
        this.permitLimit = permitLimit;
        this.window = Duration.ofMinutes(windowMinutes);
        this.askPermitLimit = askPermitLimit;
        this.askWindow = Duration.ofMinutes(askWindowMinutes);
    }

    /**
     * Sayacı artırır.
     *
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Sınır aşıldıysa beklenecek saniye; aşılmadıysa boş
     */
    public OptionalLong check(Jwt jwt, HttpServletRequest request) {
        return check("ai:", permitLimit, window, jwt, request);
    }

    /**
     * "Bana Sor" sayacını artırır.
     *
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Sınır aşıldıysa beklenecek saniye; aşılmadıysa boş
     */
    public OptionalLong checkAsk(Jwt jwt, HttpServletRequest request) {
        return check("ask:", askPermitLimit, askWindow, jwt, request);
    }

    private OptionalLong check(String policy, int limit, Duration period, Jwt jwt, HttpServletRequest request) {
        // Anahtar v1 ile aynı: "ratelimit:" + Redis önek + "ai:" / "ask:" + "user:{sub}" ya da "ip:{ip}"
        String subject = jwt.getSubject();
        String partition = subject != null && !MatchAccess.isGuest(jwt)
            ? "user:" + subject
            : "ip:" + TokenRateLimitFilter.clientIp(request, properties.trustCloudflareHeader());
        RedisWindowCounter.Count count = counter.increment("ratelimit:" + properties.redisInstanceName() + policy + partition, period);
        if (count.value() <= limit) {
            return OptionalLong.empty();
        }

        return OptionalLong.of(Math.max(1, (count.remaining().toMillis() + 999) / 1000));
    }
}