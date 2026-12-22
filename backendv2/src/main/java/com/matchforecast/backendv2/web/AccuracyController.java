package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.problem;

import com.matchforecast.backendv2.accuracy.AccuracyReport;
import com.matchforecast.backendv2.accuracy.AccuracyService;
import com.matchforecast.backendv2.accuracy.AccuracySummaries;
import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Tahmin isabet raporları; v1'deki /api/accuracy ve /api/accuracy/summary uçlarıyla aynı yollar ve gövdeler (AccuracyService).
 * - GET /api/v2/accuracy?days=: ayrıntılı rapor (accuracy.view yetkisi; Admin örtük olarak sahip).
 * - GET /api/v2/accuracy/summary: ana sayfa isabet şeridi (giriş yapmış herkes, misafir dahil).
 * - GET /api/v2/accuracy/summary/recent?before=: "Son değerlendirilen maçlar"ın sonraki sayfası (imleçli).
 * - GET /api/v2/accuracy/summary/showcase: giriş ekranının sol bölümü (girişsiz; yalnızca tek maçın sonucu döner).
 */
@RestController
@RequestMapping("/api/v2/accuracy")
public class AccuracyController {

    private final AccuracyService accuracy;

    /**
     * @param accuracy İsabet raporları
     */
    public AccuracyController(AccuracyService accuracy) {
        this.accuracy = accuracy;
    }

    /**
     * @param days Son kaç gün (bugün dahil, başlama saatine göre); 1–180, varsayılan 30
     * @param jwt Doğrulanmış token
     * @return Rapor
     */
    @GetMapping
    public ResponseEntity<?> report(@RequestParam(defaultValue = "30") int days, @AuthenticationPrincipal Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, MatchesController.ACCURACY_VIEW_PERMISSION)
            ? ResponseEntity.ok(accuracy.report(days, AccuracyReport.RECENT_COUNT))
            : forbidden();
    }

    /**
     * @param jwt Doğrulanmış token (misafirin listesi daha uzun)
     * @return Ana sayfa isabet şeridi
     */
    @GetMapping("/summary")
    public ResponseEntity<?> summary(@AuthenticationPrincipal Jwt jwt) {
        return ResponseEntity.ok(accuracy.summary(MatchAccess.isGuest(jwt)));
    }

    /**
     * @param before Önceki sayfanın son satırının imleci; yoksa ilk sayfa
     * @param jwt Doğrulanmış token (misafirin sayfası daha uzun)
     * @return Sayfa ve sonraki sayfanın imleci; geçersiz imleç 400
     */
    @GetMapping("/summary/recent")
    public ResponseEntity<?> recent(@RequestParam(required = false) String before, @AuthenticationPrincipal Jwt jwt) {
        AccuracySummaries.Cursor cursor = null;
        if (before != null) {
            cursor = AccuracySummaries.parseCursor(before);
            if (cursor == null) {
                return problem(HttpStatus.BAD_REQUEST, Lang.t("Geçersiz imleç.", "Invalid cursor."));
            }
        }

        return ResponseEntity.ok(accuracy.recent(cursor, MatchAccess.isGuest(jwt)));
    }

    /**
     * @return Giriş ekranı vitrini (girişsiz)
     */
    @GetMapping("/summary/showcase")
    public ResponseEntity<?> showcase() {
        return ResponseEntity.ok(accuracy.showcase());
    }
}