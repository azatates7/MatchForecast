package com.matchforecast.backendv2.web;

import java.time.format.DateTimeFormatter;

import com.matchforecast.backendv2.account.AuthService;
import com.matchforecast.backendv2.account.LoginOutcome;
import com.matchforecast.backendv2.account.TokenResponse;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * Giriş, token yenileme ve çıkış; istek / yanıt biçimleri ve HTTP kodları v1'deki /api/auth ile aynı.
 * V1 ve v2 aynı tabloları kullandığı için bir taraftan alınan refresh token diğer tarafta da yenilenebilir.
 * Giriş, refresh ve şifre sıfırlama uçlarına IP başına hız sınırı uygulanır (TokenRateLimitFilter).
 * Henüz yok: 2FA ikinci adımı, misafir / Google girişi ve kayıt.
 */
@RestController
@RequestMapping("/api/v2/auth")
public class AuthController {

    private static final DateTimeFormatter HOUR_MINUTE = DateTimeFormatter.ofPattern("HH:mm").withZone(TokenResponse.ISTANBUL);

    private final AuthService auth;

    /**
     * @param auth Giriş servisi
     */
    public AuthController(AuthService auth) {
        this.auth = auth;
    }

    /**
     * Kullanıcı adı ve şifre ile token.
     * 200 token, 401 başarısız (sebep sızdırılmaz), 403 2FA gerekli (v1'den giriş), 410 hesap silinmiş, 423 hesap kilitli.
     *
     * @param request Kullanıcı adı ve şifre
     * @return Token veya hata
     */
    @PostMapping("/token")
    public ResponseEntity<?> token(@RequestBody TokenRequest request) {
        if (isBlank(request.username()) || isBlank(request.password())) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Kullanıcı adı ve şifre gerekli.", "User name and password are required."));
        }

        LoginOutcome outcome = auth.login(request.username(), request.password());
        if (outcome.token() != null) {
            return ResponseEntity.ok(outcome.token());
        }

        if (outcome.twoFactorRequired()) {
            ProblemDetail problem = ProblemDetail.forStatusAndDetail(HttpStatus.FORBIDDEN, Lang.t(
                "Bu hesapta iki adımlı doğrulama açık; şimdilik v1 üzerinden giriş yapın.",
                "Two-step verification is enabled for this account; sign in through v1 for now."));
            problem.setProperty("twoFactorRequired", true);

            return ResponseEntity.status(HttpStatus.FORBIDDEN).body(problem);
        }

        if (outcome.deletedUserName() != null) {
            ProblemDetail problem = ProblemDetail.forStatusAndDetail(HttpStatus.GONE, Lang.t(
                "Bu hesap silinmiş. Aynı e-postayla kayıt olarak hesabını yeniden açabilirsin.",
                "This account has been deleted. Sign up again with the same e-mail to reopen it."));
            problem.setProperty("accountDeleted", true);
            problem.setProperty("userName", outcome.deletedUserName());
            problem.setProperty("email", outcome.deletedEmail());

            return ResponseEntity.status(HttpStatus.GONE).body(problem);
        }

        if (outcome.lockedUntil() != null) {
            String at = HOUR_MINUTE.format(outcome.lockedUntil());

            return problem(HttpStatus.LOCKED, Lang.t(
                "Çok fazla hatalı deneme yapıldı. Hesap " + at + "'e kadar kilitlendi; sonra tekrar deneyin.",
                "Too many failed attempts. The account is locked until " + at + "; try again later."));
        }

        return problem(HttpStatus.UNAUTHORIZED, Lang.t("Kullanıcı adı veya şifre hatalı.", "Incorrect user name or password."));
    }

    /**
     * Refresh token ile yeni token çifti; gönderilen token geçersiz olur.
     *
     * @param request Refresh token
     * @return Token veya 401
     */
    @PostMapping("/refresh")
    public ResponseEntity<?> refresh(@RequestBody RefreshTokenRequest request) {
        if (isBlank(request.refreshToken())) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Refresh token gerekli.", "Refresh token is required."));
        }

        return auth.refresh(request.refreshToken())
            .<ResponseEntity<?>>map(ResponseEntity::ok)
            .orElseGet(() -> problem(HttpStatus.UNAUTHORIZED,
                Lang.t("Oturumun süresi doldu, tekrar giriş yapın.", "Your session has expired, please sign in again.")));
    }

    /**
     * Çıkış: refresh token iptal edilir. Access token süresi dolana kadar geçerli kalır (kısa ömürlüdür).
     *
     * @param request Refresh token
     * @return 204
     */
    @PostMapping("/revoke")
    public ResponseEntity<Void> revoke(@RequestBody RefreshTokenRequest request) {
        if (!isBlank(request.refreshToken())) {
            auth.revoke(request.refreshToken());
        }

        return ResponseEntity.noContent().build();
    }

    /**
     * Şifre sıfırlama bağlantısı gönderir; e-posta kayıtlı olsun olmasın 204 döner (hangi e-postaların kayıtlı olduğu anlaşılmasın).
     *
     * @param request E-posta
     * @return 204 ya da geçersiz e-postada 400
     */
    @PostMapping("/forgot-password")
    public ResponseEntity<?> forgotPassword(@RequestBody ForgotPasswordRequest request) {
        String email = request.email();
        if (isBlank(email) || email.length() > 256 || !email.contains("@")) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Geçerli bir e-posta adresi girin.", "Enter a valid e-mail address."));
        }

        auth.requestPasswordReset(email);

        return ResponseEntity.noContent().build();
    }

    /**
     * E-postadaki bağlantının token'ı ile yeni şifre; tüm açık oturumlar kapanır.
     *
     * @param request Token ve yeni şifre
     * @return 204 ya da 400
     */
    @PostMapping("/reset-password")
    public ResponseEntity<?> resetPassword(@RequestBody ResetPasswordRequest request) {
        if (isBlank(request.token()) || request.token().length() > 200) {
            return problem(HttpStatus.BAD_REQUEST, invalidResetLink());
        }

        String passwordError = passwordError(request.password());
        if (passwordError != null) {
            return problem(HttpStatus.BAD_REQUEST, passwordError);
        }

        if (!auth.resetPassword(request.token(), request.password())) {
            return problem(HttpStatus.BAD_REQUEST, invalidResetLink());
        }

        return ResponseEntity.noContent().build();
    }

    /**
     * Yeni şifre kuralı (v1'deki MinLength(8), MaxLength(128)).
     *
     * @param password Şifre
     * @return Hata metni; geçerliyse null
     */
    static String passwordError(String password) {
        if (password == null || password.length() < 8 || password.length() > 128) {
            return Lang.t("Şifre 8 ile 128 karakter arasında olmalı.", "The password must be between 8 and 128 characters.");
        }

        return null;
    }

    private static String invalidResetLink() {
        return Lang.t("Bağlantı geçersiz veya süresi dolmuş. Yeni bir sıfırlama bağlantısı isteyin.",
            "The link is invalid or has expired. Request a new reset link.");
    }

    /**
     * RFC 7807 hata yanıtı (v1'deki Problem() gibi).
     *
     * @param status HTTP durumu
     * @param detail Kullanıcıya gösterilecek metin
     * @return Yanıt
     */
    private static ResponseEntity<?> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }

    /**
     * @param value Değer
     * @return Null veya boşsa true
     */
    private static boolean isBlank(String value) {
        return value == null || value.isBlank();
    }

    /**
     * V1'deki GetTokenRequest; alan adları aynı (username, password).
     *
     * @param username Kullanıcı adı
     * @param password Şifre
     */
    public record TokenRequest(String username, String password) {
    }

    /**
     * V1'deki RefreshTokenRequest.
     *
     * @param refreshToken Ham refresh token
     */
    public record RefreshTokenRequest(String refreshToken) {
    }

    /**
     * V1'deki ForgotPasswordRequest.
     *
     * @param email E-posta
     */
    public record ForgotPasswordRequest(String email) {
    }

    /**
     * V1'deki ResetPasswordRequest; alan adları aynı (token, password).
     *
     * @param token E-postadaki bağlantının token'ı
     * @param password Yeni şifre
     */
    public record ResetPasswordRequest(String token, String password) {
    }
}