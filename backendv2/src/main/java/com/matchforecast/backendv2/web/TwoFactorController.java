package com.matchforecast.backendv2.web;

import com.matchforecast.backendv2.account.TwoFactorSettings;
import com.matchforecast.backendv2.matches.MatchAccess;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * Kendi iki adımlı doğrulaması; v1'deki /api/me/2fa ile aynı uç noktalar ve gövdeler. Misafire kapalı (403).
 * POST uçları IP başına istek sınırına tabidir (TokenRateLimitFilter).
 */
@RestController
@RequestMapping("/api/v2/me/2fa")
public class TwoFactorController {

    private final TwoFactorSettings settings;

    /**
     * @param settings 2FA yönetimi
     */
    public TwoFactorController(TwoFactorSettings settings) {
        this.settings = settings;
    }

    /**
     * @param jwt Doğrulanmış token
     * @return enabled, recoveryCodesLeft
     */
    @GetMapping
    public ResponseEntity<?> status(@AuthenticationPrincipal Jwt jwt) {
        return MatchAccess.isGuest(jwt) ? guest() : toResponse(settings.status(userId(jwt)));
    }

    /**
     * @param jwt Doğrulanmış token
     * @return secret, otpAuthUri, qrCodePng; 2FA açıksa 409
     */
    @PostMapping("/setup")
    public ResponseEntity<?> setup(@AuthenticationPrincipal Jwt jwt) {
        return MatchAccess.isGuest(jwt) ? guest() : toResponse(settings.setup(userId(jwt)));
    }

    /**
     * @param jwt Doğrulanmış token
     * @param request Authenticator kodu
     * @return recoveryCodes; kod hatalıysa 400
     */
    @PostMapping("/enable")
    public ResponseEntity<?> enable(@AuthenticationPrincipal Jwt jwt, @RequestBody TwoFactorCodeRequest request) {
        return MatchAccess.isGuest(jwt) ? guest() : toResponse(settings.enable(userId(jwt), request.code()));
    }

    /**
     * @param jwt Doğrulanmış token
     * @param request Authenticator kodu veya kurtarma kodu
     * @return 204; kod hatalıysa ya da hesap Admin ise 400
     */
    @PostMapping("/disable")
    public ResponseEntity<?> disable(@AuthenticationPrincipal Jwt jwt, @RequestBody TwoFactorCodeRequest request) {
        return MatchAccess.isGuest(jwt) ? guest() : toResponse(settings.disable(userId(jwt), request.code()));
    }

    /**
     * @param jwt Doğrulanmış token
     * @param request Authenticator kodu veya kurtarma kodu
     * @return recoveryCodes; kod hatalıysa 400
     */
    @PostMapping("/recovery-codes")
    public ResponseEntity<?> recoveryCodes(@AuthenticationPrincipal Jwt jwt, @RequestBody TwoFactorCodeRequest request) {
        return MatchAccess.isGuest(jwt) ? guest() : toResponse(settings.regenerateRecoveryCodes(userId(jwt), request.code()));
    }

    private static int userId(Jwt jwt) {
        return Integer.parseInt(jwt.getSubject());
    }

    private static ResponseEntity<?> toResponse(TwoFactorSettings.Outcome outcome) {
        if (outcome.status() != null) {
            return ResponseEntity.status(outcome.status()).body(ProblemDetail.forStatusAndDetail(outcome.status(), outcome.error()));
        }

        return outcome.body() == null ? ResponseEntity.noContent().build() : ResponseEntity.ok(outcome.body());
    }

    private static ResponseEntity<?> guest() {
        return ResponseEntity.status(HttpStatus.FORBIDDEN).body(ProblemDetail.forStatusAndDetail(HttpStatus.FORBIDDEN,
            Lang.t("Misafir hesabında iki adımlı doğrulama kullanılamaz.", "Two-step verification is not available for the guest account.")));
    }

    /**
     * V1'deki TwoFactorCodeRequest.
     *
     * @param code Kod
     */
    public record TwoFactorCodeRequest(String code) {
    }
}