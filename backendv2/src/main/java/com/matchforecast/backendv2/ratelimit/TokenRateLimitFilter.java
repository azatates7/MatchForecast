package com.matchforecast.backendv2.ratelimit;

import java.io.IOException;
import java.time.Duration;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Set;

import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.web.Lang;
import jakarta.servlet.FilterChain;
import jakarta.servlet.ServletException;
import jakarta.servlet.http.HttpServletRequest;
import jakarta.servlet.http.HttpServletResponse;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.stereotype.Component;
import org.springframework.web.filter.OncePerRequestFilter;
import tools.jackson.databind.json.JsonMapper;

/**
 * Giriş, refresh, kayıt ve şifre uçlarına IP başına hız sınırı; v1'deki "token" policy ile aynı kural ve aynı sayaç.
 * Varsayılan: 60 saniyede 10 istek (RateLimiting__TokenPermitLimit, RateLimiting__TokenWindowSeconds); aşılınca beklemeden 429 + Retry-After.
 * Şifre denemeye karşı ek korumadır; hesap kilitleme (Auth__MaxFailedLoginAttempts) ayrıca çalışır.
 * Çıkış (revoke) v1'deki gibi sınırsızdır.
 */
@Component
public class TokenRateLimitFilter extends OncePerRequestFilter {

    static final Set<String> LIMITED_PATHS = Set.of("/api/v2/auth/token", "/api/v2/auth/refresh", "/api/v2/auth/forgot-password",
        "/api/v2/auth/reset-password", "/api/v2/me/password", "/api/v2/auth/register", "/api/v2/auth/register/verify",
        "/api/v2/auth/2fa", "/api/v2/auth/guest", "/api/v2/auth/google",
        "/api/v2/me/2fa/setup", "/api/v2/me/2fa/enable", "/api/v2/me/2fa/disable", "/api/v2/me/2fa/recovery-codes",
        "/api/v2/me/phone", "/api/v2/me/phone/verify", "/api/v2/auth/phone-recovery", "/api/v2/auth/phone-recovery/verify");

    private final RedisWindowCounter counter;
    private final RateLimitProperties properties;
    private final JsonMapper json;

    /**
     * @param counter Sayaç
     * @param properties Hız sınırı ayarları
     * @param json JSON eşleyici
     */
    public TokenRateLimitFilter(RedisWindowCounter counter, RateLimitProperties properties, JsonMapper json) {
        this.counter = counter;
        this.properties = properties;
        this.json = json;
    }

    /**
     * Yalnızca giriş ve refresh POST istekleri sayılır.
     *
     * @param request İstek
     * @return Sınırlanmayacaksa true
     */
    @Override
    protected boolean shouldNotFilter(HttpServletRequest request) {
        return !"POST".equals(request.getMethod()) || !LIMITED_PATHS.contains(request.getRequestURI());
    }

    /**
     * Sayacı artırır; limit aşıldıysa isteği controller'a göndermeden 429 döner.
     *
     * @param request İstek
     * @param response Yanıt
     * @param chain Filtre zinciri
     * @throws ServletException Zincir hatası
     * @throws IOException Yazma hatası
     */
    @Override
    protected void doFilterInternal(HttpServletRequest request, HttpServletResponse response, FilterChain chain)
        throws ServletException, IOException {
        // Anahtar v1 ile aynı: "ratelimit:" + Redis önek + "token:" + IP
        String key = "ratelimit:" + properties.redisInstanceName() + "token:" + clientIp(request);
        RedisWindowCounter.Count count = counter.increment(key, Duration.ofSeconds(properties.tokenWindowSeconds()));
        if (count.value() <= properties.tokenPermitLimit()) {
            chain.doFilter(request, response);

            return;
        }

        long seconds = Math.max(1, (count.remaining().toMillis() + 999) / 1000);
        String detail = Lang.t(request,
            "Çok fazla istek gönderildi. " + seconds + " saniye sonra tekrar deneyin.",
            "Too many requests. Please try again in " + seconds + " seconds.", "Zu viele Anfragen. Versuche es in " + seconds + " Sekunden erneut.");

        // V1'deki gibi ProblemDetails biçimi: frontend hata metnini "detail" alanından okur.
        Map<String, Object> problem = new LinkedHashMap<>();
        problem.put("type", "about:blank");
        problem.put("title", "Too Many Requests");
        problem.put("status", HttpStatus.TOO_MANY_REQUESTS.value());
        problem.put("detail", detail);
        problem.put("instance", request.getRequestURI());

        response.setStatus(HttpStatus.TOO_MANY_REQUESTS.value());
        response.setHeader("Retry-After", String.valueOf(seconds));
        response.setContentType(MediaType.APPLICATION_PROBLEM_JSON_VALUE);
        response.setCharacterEncoding("UTF-8");
        response.getWriter().write(json.writeValueAsString(problem));
    }

    /**
     * İstemci IP'si; v1'deki ClientIp ile aynı kural.
     * Cloudflare => cloudflared => nginx => API zincirinde bağlantı adresi cloudflared container'ıdır ve herkes için aynıdır; gerçek IP CF-Connecting-IP başlığındadır.
     *
     * @param request İstek
     * @return IP
     */
    String clientIp(HttpServletRequest request) {
        return clientIp(request, properties.trustCloudflareHeader());
    }

    /**
     * İstemci IP'si; AI hız sınırı da aynı kuralı kullanır.
     *
     * @param request İstek
     * @param trustCloudflareHeader CF-Connecting-IP başlığına güvenilsin mi
     * @return IP
     */
    public static String clientIp(HttpServletRequest request, boolean trustCloudflareHeader) {
        String cloudflareIp = request.getHeader("CF-Connecting-IP");
        if (trustCloudflareHeader && cloudflareIp != null && !cloudflareIp.isBlank()) {
            return cloudflareIp.trim();
        }

        String remote = request.getRemoteAddr();

        return remote == null ? "unknown" : remote;
    }
}