package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.forbidden;

import com.matchforecast.backendv2.admin.AiUsageReport;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * AI kullanım ve tahmini maliyet raporu (ai-usage.view yetkisi; Admin örtük olarak sahip); v1'deki /api/ai-usage ile aynı gövde (AiUsageReport).
 * Misafir ve normal kullanıcılar 403 alır.
 */
@RestController
@RequestMapping("/api/v2/ai-usage")
public class AiUsageController {

    public static final String AI_USAGE_VIEW = "ai-usage.view";

    private final AiUsageReport report;

    /**
     * @param report Rapor
     */
    public AiUsageController(AiUsageReport report) {
        this.report = report;
    }

    /**
     * @param days Son kaç gün (bugün dahil); 1–90, varsayılan 30
     * @param jwt Doğrulanmış token
     * @return Rapor
     */
    @GetMapping
    public ResponseEntity<?> get(@RequestParam(defaultValue = "30") int days, @AuthenticationPrincipal Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, AI_USAGE_VIEW) ? ResponseEntity.ok(report.build(days)) : forbidden();
    }
}