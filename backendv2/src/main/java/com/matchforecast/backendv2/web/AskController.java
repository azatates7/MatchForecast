package com.matchforecast.backendv2.web;

import java.util.OptionalLong;

import com.matchforecast.backendv2.ai.AiException;
import com.matchforecast.backendv2.ask.AskService;
import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.matches.ApiFootballException;
import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.models.request.AskRequest;
import com.matchforecast.backendv2.ratelimit.AiRateLimit;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.ExceptionHandler;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * "Bana Sor" sohbeti; v1'deki POST /api/ask ile aynı istek, aynı yanıt ve aynı hız sınırı (kullanıcı başına, misafir IP'ye göre).
 */
@RestController
@RequestMapping("/api/v2/ask")
public class AskController {

    private final AskService ask;
    private final AiRateLimit rateLimit;
    private final RateLimitProperties properties;

    /**
     * @param ask Sohbet servisi
     * @param rateLimit Hız sınırı
     * @param properties Cloudflare başlıklarına güvenilip güvenilmeyeceği buradan okunur
     */
    public AskController(AskService ask, AiRateLimit rateLimit, RateLimitProperties properties) {
        this.ask = ask;
        this.rateLimit = rateLimit;
        this.properties = properties;
    }

    /**
     * Soruyu kayıtlı maç analizleriyle cevaplar; yeni tahmin üretmez.
     *
     * @param body Soru ve varsa ekranda açık maç
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Cevap ve dayandığı maçlar; 400, 429, 502 ya da 503
     */
    @PostMapping
    public ResponseEntity<?> post(@RequestBody AskRequest body, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        OptionalLong retryAfter = rateLimit.checkAsk(jwt, request);
        if (retryAfter.isPresent()) {
            long seconds = retryAfter.getAsLong();

            return ResponseEntity.status(HttpStatus.TOO_MANY_REQUESTS)
                .header("Retry-After", String.valueOf(seconds))
                .body(ProblemDetail.forStatusAndDetail(HttpStatus.TOO_MANY_REQUESTS, Lang.t(request,
                    "Çok fazla istek gönderildi. " + seconds + " saniye sonra tekrar deneyin.",
                    "Too many requests. Please try again in " + seconds + " seconds.",
                    "Zu viele Anfragen. Versuche es in " + seconds + " Sekunden erneut.")));
        }

        if (!body.hasValidQuestion()) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Soru 2-300 karakter olmalı.", "The question must be 2-300 characters long."));
        }

        if (!body.hasValidTeam()) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Takım \"home\" ya da \"away\" olmalı.", "The team must be \"home\" or \"away\"."));
        }

        return ResponseEntity.ok(ask.ask(body, jwt, MatchAccess.guestLeague(request, properties.trustCloudflareHeader())));
    }

    /**
     * Sohbet kapalı, sınır doldu ya da cevap okunamadı; mesaj kullanıcıya gösterilir.
     *
     * @param ex Hata
     * @return Hata yanıtı
     */
    @ExceptionHandler(ForecastException.class)
    public ResponseEntity<ProblemDetail> onForecastError(ForecastException ex) {
        return problem(ex.getStatus(), ex.getMessage());
    }

    /**
     * @param ex AI sağlayıcı hatası
     * @return Hata yanıtı
     */
    @ExceptionHandler(AiException.class)
    public ResponseEntity<ProblemDetail> onAiError(AiException ex) {
        return problem(ex.getStatus(), ex.getMessage());
    }

    /**
     * @param ex API-Football hatası (açık maç okunamadı)
     * @return Hata yanıtı
     */
    @ExceptionHandler(ApiFootballException.class)
    public ResponseEntity<ProblemDetail> onApiFootballError(ApiFootballException ex) {
        return problem(ex.getStatus(), ex.getMessage());
    }

    private static ResponseEntity<ProblemDetail> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }
}
