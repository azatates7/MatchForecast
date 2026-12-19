package com.matchforecast.backendv2.web;

import java.time.LocalDate;
import java.time.format.DateTimeParseException;
import java.util.List;

import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.matches.ApiFootballException;
import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchSummary;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.ExceptionHandler;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Maç listesi ve tek maç; v1'deki /api/matches ve /api/matches/{id} ile aynı yanıt ve aynı erişim kuralları (MatchAccess).
 * Uçlar giriş ister (misafir de token'la gelir).
 */
@RestController
@RequestMapping("/api/v2/matches")
public class MatchesController {

    private final MatchProvider matches;
    private final RateLimitProperties rateLimit;

    /**
     * @param matches Maç sağlayıcı
     * @param rateLimit Cloudflare başlıklarına güvenilip güvenilmeyeceği buradan okunur
     */
    public MatchesController(MatchProvider matches, RateLimitProperties rateLimit) {
        this.matches = matches;
        this.rateLimit = rateLimit;
    }

    /**
     * Verilen günün maçları; tarih yoksa veya geçersizse bugün (İstanbul).
     * Misafir: yalnızca bugünün kendi ligindeki maçları. Matches.any-date yetkisi olmayanlar: bugün ve yarın (aksi halde 400).
     * Bugünün listesinde dün akşam başlayıp hâlâ süren maçlar da var.
     *
     * @param date Gün (yyyy-MM-dd)
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maçlar
     */
    @GetMapping
    public ResponseEntity<?> getMatches(@RequestParam(required = false) String date, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        LocalDate today = matches.today();
        if (MatchAccess.isGuest(jwt)) {
            boolean abroad = MatchAccess.isAbroad(request, rateLimit.trustCloudflareHeader());

            return ResponseEntity.ok(MatchAccess.filterForGuest(matches.getMatches(today), abroad));
        }

        LocalDate day = parseDate(date, today);
        if (!MatchAccess.isDateAllowed(jwt, day, today)) {
            return problem(HttpStatus.BAD_REQUEST,
                Lang.t("Yalnızca bugünün ve yarının maçları görüntülenebilir.", "Only today's and tomorrow's matches can be viewed."));
        }

        List<MatchSummary> result = matches.getMatchesWithCarryOver(day);

        return ResponseEntity.ok(result);
    }

    /**
     * Tek maçın güncel durumu; listede olmayan maç için (bitince listeden düşen ya da başka günden bağlantıyla açılan).
     * Misafir yalnızca bugünün kendi ligindeki maçları görür; diğerleri 404.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maç veya 404
     */
    @GetMapping("/{id}")
    public ResponseEntity<?> getMatch(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = matches.getMatch(id).orElse(null);
        boolean abroad = MatchAccess.isAbroad(request, rateLimit.trustCloudflareHeader());
        if (match == null || (MatchAccess.isGuest(jwt) && !MatchAccess.isGuestAllowedToday(match, abroad, matches.today()))) {
            return problem(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found."));
        }

        return ResponseEntity.ok(match);
    }

    /**
     * API-Football hataları (kota, plan kısıtı, erişilemiyor) kullanıcıya anlaşılır mesajla döner.
     *
     * @param ex Hata
     * @return Hata yanıtı
     */
    @ExceptionHandler(ApiFootballException.class)
    public ResponseEntity<ProblemDetail> onApiFootballError(ApiFootballException ex) {
        return ResponseEntity.status(ex.getStatus()).body(ProblemDetail.forStatusAndDetail(ex.getStatus(), ex.getMessage()));
    }

    /**
     * @param date Gün (yyyy-MM-dd)
     * @param today Bugün
     * @return Gün; yoksa veya geçersizse bugün
     */
    private static LocalDate parseDate(String date, LocalDate today) {
        if (date == null || date.isBlank()) {
            return today;
        }

        try {
            return LocalDate.parse(date.trim());
        } catch (DateTimeParseException ex) {
            return today;
        }
    }

    /**
     * @param status HTTP durumu
     * @param detail Kullanıcıya gösterilecek metin
     * @return Hata yanıtı
     */
    private static ResponseEntity<ProblemDetail> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }
}