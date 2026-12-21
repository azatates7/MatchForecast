package com.matchforecast.backendv2.web;

import java.time.format.DateTimeFormatter;
import java.util.regex.Pattern;

import com.matchforecast.backendv2.account.AuthService;
import com.matchforecast.backendv2.account.LoginOutcome;
import com.matchforecast.backendv2.account.RegistrationService;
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
 * Giriş, refresh, kayıt ve şifre sıfırlama uçlarına IP başına hız sınırı uygulanır (TokenRateLimitFilter).
 * Henüz yok: 2FA ikinci adımı, misafir / Google girişi.
 */
@RestController
@RequestMapping("/api/v2/auth")
public class AuthController {

    private static final DateTimeFormatter HOUR_MINUTE = DateTimeFormatter.ofPattern("HH:mm").withZone(TokenResponse.ISTANBUL);

    // V1'deki RegisterRequest kuralları: kullanıcı adı 3-50 karakter (harf, rakam, nokta, alt çizgi, tire); e-posta tek @, boşluksuz.
    private static final Pattern USER_NAME = Pattern.compile("^[a-zA-Z0-9._-]{3,50}$");
    private static final Pattern EMAIL = Pattern.compile("^[^@\\s]+@[^@\\s]+$");

    private final AuthService auth;
    private final RegistrationService registration;

    /**
     * @param auth Giriş servisi
     * @param registration Kayıt servisi
     */
    public AuthController(AuthService auth, RegistrationService registration) {
        this.auth = auth;
        this.registration = registration;
    }

    /**
     * Kaydın 1. adımı: bilgileri kontrol eder ve e-postaya 6 haneli kod gönderir (Auth__RegistrationCodeMinutes, 3 dk). Kullanıcı henüz oluşturulmaz.
     * 202 ve kodun son geçerlilik anı; ad / e-posta alınmışsa 409, geçersiz bilgi, geçici e-posta ya da gönderim hatasında 400.
     *
     * @param request Kayıt bilgileri
     * @return Bekleyen kayıt ya da hata
     */
    @PostMapping("/register")
    public ResponseEntity<?> register(@RequestBody RegisterRequest request) {
        String error = registerError(request);
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        RegistrationService.StartResult result = registration.start(request.userName(), request.email(), request.password(), request.displayName());
        if (result.pending() == null) {
            return problem(result.conflict() ? HttpStatus.CONFLICT : HttpStatus.BAD_REQUEST, result.error());
        }

        return ResponseEntity.status(HttpStatus.ACCEPTED).body(result.pending());
    }

    /**
     * Kaydın 2. adımı: kod doğruysa hesabı açar (e-postası doğrulanmış) ve giriş yapar. Hatalı / süresi dolmuş kodda 400.
     *
     * @param request E-posta ve kod
     * @return Token ya da hata
     */
    @PostMapping("/register/verify")
    public ResponseEntity<?> verifyRegistration(@RequestBody VerifyRegistrationRequest request) {
        if (isBlank(request.email()) || request.email().length() > 256 || !EMAIL.matcher(request.email().strip()).matches()
            || isBlank(request.code()) || request.code().length() > 20) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("E-posta ve doğrulama kodu gerekli.", "E-mail and verification code are required."));
        }

        RegistrationService.CompleteResult result = registration.complete(request.email(), request.code());
        if (result.token() == null) {
            return problem(HttpStatus.BAD_REQUEST, result.error());
        }

        return ResponseEntity.ok(result.token());
    }

    /**
     * Kayıt formunun kuralları (v1'deki RegisterRequest).
     *
     * @param request Kayıt bilgileri
     * @return Hata metni; geçerliyse null
     */
    static String registerError(RegisterRequest request) {
        if (request.userName() == null || !USER_NAME.matcher(request.userName().strip()).matches()) {
            return Lang.t("Kullanıcı adı 3-50 karakter olmalı; yalnızca harf, rakam, nokta, alt çizgi ve tire içerebilir.",
                "The user name must be 3-50 characters and may contain only letters, digits, dots, underscores and hyphens.");
        }

        if (isBlank(request.email()) || request.email().length() > 256 || !EMAIL.matcher(request.email().strip()).matches()) {
            return Lang.t("Geçerli bir e-posta adresi girin.", "Enter a valid e-mail address.");
        }

        if (request.displayName() != null && request.displayName().length() > 100) {
            return Lang.t("Görünen ad en fazla 100 karakter olabilir.", "The display name can be at most 100 characters.");
        }

        return passwordError(request.password());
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

    /**
     * V1'deki RegisterRequest; alan adları aynı.
     *
     * @param userName Kullanıcı adı
     * @param email E-posta
     * @param password Şifre
     * @param displayName Görünen ad (isteğe bağlı)
     */
    public record RegisterRequest(String userName, String email, String password, String displayName) {
    }

    /**
     * V1'deki VerifyRegistrationRequest.
     *
     * @param email E-posta
     * @param code E-postaya gönderilen 6 haneli kod
     */
    public record VerifyRegistrationRequest(String email, String code) {
    }
}