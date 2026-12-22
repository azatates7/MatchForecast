package com.matchforecast.backendv2.web;

import com.matchforecast.backendv2.account.PhoneVerificationService;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * Yöneticinin kendi kurtarma telefonu (yönetim paneli => Güvenlik); v1'deki /api/me/phone ile aynı istek, yanıt ve HTTP kodları.
 * Her yönetici yalnızca kendi numarasını görür (maskeli) ve değiştirir: kullanıcı id'si token'dan gelir.
 * Yalnızca Admin rolü token'da olan, aktif ve silinmemiş kullanıcı; diğerleri 403. Silme ucu yoktur (v1 gibi).
 * Akış: POST (numara => SMS kodu, 202) => POST verify (kod doğruysa numara kaydedilir, güncel durum döner). Ayrıntılar: PhoneVerificationService.
 * POST uçlarına IP başına hız sınırı uygulanır (TokenRateLimitFilter).
 */
@RestController
@RequestMapping("/api/v2/me/phone")
public class PhoneController {

    private final PhoneVerificationService phones;

    /**
     * @param phones Telefon doğrulama servisi
     */
    public PhoneController(PhoneVerificationService phones) {
        this.phones = phones;
    }

    /**
     * @param jwt Token
     * @return Kayıtlı numaranın maskeli hali ve bekleyen değişiklik ya da 403
     */
    @GetMapping
    public ResponseEntity<?> get(@AuthenticationPrincipal Jwt jwt) {
        Integer userId = currentAdmin(jwt);
        if (userId == null) {
            return forbidden();
        }

        return ResponseEntity.ok(phones.status(userId));
    }

    /**
     * Ekleme / değiştirmenin 1. adımı: yeni numaraya kod gönderir.
     *
     * @param jwt Token
     * @param request Numara
     * @return 202 gönderildi; 400 geçersiz; 403; 409 zaten kayıtlı; 429 bekleme süresi
     */
    @PostMapping
    public ResponseEntity<?> start(@AuthenticationPrincipal Jwt jwt, @RequestBody PhoneRequest request) {
        Integer userId = currentAdmin(jwt);
        if (userId == null) {
            return forbidden();
        }

        String error = AdminResponses.required(request.phone(), 32, "Telefon", "Phone");
        if (error != null) {
            return AdminResponses.problem(HttpStatus.BAD_REQUEST, error);
        }

        PhoneVerificationService.StartResult result = phones.startChange(userId, request.phone());
        if (result.sent() == null) {
            return AdminResponses.problem(result.status(), result.error());
        }

        return ResponseEntity.status(HttpStatus.ACCEPTED).body(result.sent());
    }

    /**
     * Ekleme / değiştirmenin 2. adımı: kod doğruysa numara kaydedilir.
     *
     * @param jwt Token
     * @param request SMS kodu
     * @return Güncel durum ya da 400 / 403
     */
    @PostMapping("/verify")
    public ResponseEntity<?> verify(@AuthenticationPrincipal Jwt jwt, @RequestBody PhoneCodeRequest request) {
        Integer userId = currentAdmin(jwt);
        if (userId == null) {
            return forbidden();
        }

        String error = AdminResponses.required(request.code(), 16, "Kod", "Code");
        if (error == null) {
            error = phones.verifyChange(userId, request.code());
        }

        if (error != null) {
            return AdminResponses.problem(HttpStatus.BAD_REQUEST, error);
        }

        return ResponseEntity.ok(phones.status(userId));
    }

    /**
     * @param jwt Token
     * @return Admin rolü token'da olan aktif, silinmemiş kullanıcının id'si; değilse null
     */
    private Integer currentAdmin(Jwt jwt) {
        Integer userId = jwt == null || !V1JwtClaims.roles(jwt).contains(V1JwtClaims.ADMIN_ROLE) ? null : AdminResponses.currentUserId(jwt);

        return userId != null && phones.isActiveUser(userId) ? userId : null;
    }

    private static ResponseEntity<?> forbidden() {
        return AdminResponses.problem(HttpStatus.FORBIDDEN, Lang.t("Kurtarma telefonu yalnızca yönetici hesaplarında kullanılabilir.",
            "A recovery phone is only available for admin accounts."));
    }

    /**
     * V1'deki PhoneRequest.
     *
     * @param phone Numara (ülke kodlu ya da Türkiye yurt içi biçim)
     */
    public record PhoneRequest(String phone) {
    }

    /**
     * V1'deki PhoneCodeRequest.
     *
     * @param code SMS ile gelen 6 haneli kod
     */
    public record PhoneCodeRequest(String code) {
    }
}