package com.matchforecast.backendv2.web;

import java.time.format.DateTimeFormatter;
import java.util.regex.Pattern;

import com.matchforecast.backendv2.account.AuthService;
import com.matchforecast.backendv2.account.GoogleIdTokenValidator;
import com.matchforecast.backendv2.account.GoogleLoginService;
import com.matchforecast.backendv2.account.LoginOutcome;
import com.matchforecast.backendv2.account.PhoneVerificationService;
import com.matchforecast.backendv2.account.RegistrationService;
import com.matchforecast.backendv2.account.TokenResponse;
import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.matches.MatchAccess;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * Giriş, token yenileme ve çıkış; istek / yanıt biçimleri ve HTTP kodları v1'deki /api/auth ile aynı.
 * V1 ve v2 aynı tabloları kullandığı için bir taraftan alınan refresh token diğer tarafta da yenilenebilir.
 * Giriş, refresh, kayıt ve şifre sıfırlama uçlarına IP başına hız sınırı uygulanır (TokenRateLimitFilter).
 * Google girişi: Google Identity Services butonunun verdiği ID token doğrulanır (GoogleIdTokenValidator), bizim token çiftimiz ya da 2FA challenge döner.
 * SMS ile şifre kurtarma (yalnızca kurtarma telefonu doğrulanmış yöneticiler): phone-recovery => phone-recovery/verify => reset-password.
 */
@RestController
@RequestMapping("/api/v2/auth")
public class AuthController {

    private static final DateTimeFormatter HOUR_MINUTE = DateTimeFormatter.ofPattern("HH:mm").withZone(TokenResponse.ISTANBUL);

    // V1'deki RegisterRequest kuralları: kullanıcı adı 3-50 karakter (harf, rakam, nokta, alt çizgi, tire); e-posta tek @, boşluksuz.
    private static final Pattern USER_NAME = Pattern.compile("^[a-zA-Z0-9._-]{3,50}$");
    static final Pattern EMAIL = Pattern.compile("^[^@\\s]+@[^@\\s]+$");

    private final AuthService auth;
    private final RegistrationService registration;
    private final RateLimitProperties rateLimit;
    private final String googleClientId;
    private final GoogleIdTokenValidator googleTokens;
    private final GoogleLoginService googleLogin;
    private final PhoneVerificationService phones;

    /**
     * @param auth Giriş servisi
     * @param registration Kayıt servisi
     * @param rateLimit Hız sınırı ayarları (Cloudflare ülke başlığına güvenilsin mi)
     * @param googleClientId Google girişi Client ID; boşsa Google butonu gösterilmez
     * @param googleTokens Google ID token doğrulayıcı
     * @param googleLogin Google ile giriş
     * @param phones Kurtarma telefonu (SMS ile şifre kurtarma)
     */
    public AuthController(AuthService auth, RegistrationService registration, RateLimitProperties rateLimit,
                          @Value("${matchforecast.auth.google-client-id:}") String googleClientId, GoogleIdTokenValidator googleTokens,
                          GoogleLoginService googleLogin, PhoneVerificationService phones) {
        this.auth = auth;
        this.registration = registration;
        this.rateLimit = rateLimit;
        this.googleClientId = googleClientId;
        this.googleTokens = googleTokens;
        this.googleLogin = googleLogin;
        this.phones = phones;
    }

    /**
     * Google ile giriş; v1'deki POST /api/auth/google.
     * 200 token ya da 2FA challenge, 410 hesap silinmiş, diğer her şey (geçersiz token, doğrulanmamış e-posta, pasif hesap, Google girişi kapalı) 401.
     *
     * @param request Google ID token
     * @return Token veya hata
     */
    @PostMapping("/google")
    public ResponseEntity<?> google(@RequestBody GoogleLoginRequest request) {
        GoogleIdTokenValidator.GoogleUser user = request.idToken() == null || request.idToken().length() > 4096 ? null : googleTokens.validate(request.idToken());
        LoginOutcome outcome = user == null ? LoginOutcome.failed() : googleLogin.login(user);

        return toResult(outcome, Lang.t("Google ile giriş yapılamadı.", "Google sign-in failed.", "Die Anmeldung mit Google ist fehlgeschlagen."));
    }

    /**
     * Giriş ekranı ayarları; v1'deki GET /api/auth/config ile aynı gövde.
     * Varsayılan dil ve misafir ligi isteğin geldiği ülkeye göredir (MatchAccess.defaultLang, guestLeague).
     *
     * @param request İstek (ülke başlığı)
     * @return googleClientId, guestLoginEnabled, defaultLang, guestLeague
     */
    @GetMapping("/config")
    public AuthConfigResponse config(HttpServletRequest request) {
        boolean trusted = rateLimit.trustCloudflareHeader();

        return new AuthConfigResponse(googleClientId == null || googleClientId.isBlank() ? null : googleClientId, auth.isGuestLoginEnabled(),
            MatchAccess.defaultLang(request, trusted), MatchAccess.guestLeague(request, trusted).key());
    }

    /**
     * Şifresiz misafir girişi ("Misafir olarak devam et"); misafir hesabı yoksa 404.
     *
     * @return Token veya 404
     */
    @PostMapping("/guest")
    public ResponseEntity<?> guest() {
        return auth.guestLogin()
            .<ResponseEntity<?>>map(ResponseEntity::ok)
            .orElseGet(() -> problem(HttpStatus.NOT_FOUND, Lang.t("Misafir girişi şu an kapalı.", "Guest sign-in is currently disabled.",
                "Die Gastanmeldung ist derzeit deaktiviert.")));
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
                "The user name must be 3-50 characters and may contain only letters, digits, dots, underscores and hyphens.",
                "Der Benutzername muss 3-50 Zeichen lang sein und darf nur Buchstaben, Ziffern, '.', '_' und '-' enthalten.");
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
     * 200 token ya da 2FA challenge (twoFactorRequired, twoFactorToken, expiresAt, expiresInSeconds; kod POST /2fa ile gönderilir), 401 başarısız (sebep sızdırılmaz), 410 hesap silinmiş, 423 hesap kilitli.
     *
     * @param request Kullanıcı adı ve şifre
     * @return Token veya hata
     */
    @PostMapping("/token")
    public ResponseEntity<?> token(@RequestBody TokenRequest request) {
        if (isBlank(request.username()) || isBlank(request.password())) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Kullanıcı adı ve şifre gerekli.", "User name and password are required."));
        }

        return toResult(auth.login(request.username(), request.password()),
            Lang.t("Kullanıcı adı veya şifre hatalı.", "Incorrect user name or password.", "Benutzername oder Passwort ist falsch."));
    }

    /**
     * Giriş ikinci adımı: şifre adımının verdiği twoFactorToken + authenticator kodu (veya kurtarma kodu).
     * 200 token, 401 kod hatalı ya da adımın süresi dolmuş, 423 hesap kilitli.
     *
     * @param request Challenge token ve kod
     * @return Token veya hata
     */
    @PostMapping("/2fa")
    public ResponseEntity<?> twoFactor(@RequestBody TwoFactorLoginRequest request) {
        String failed = Lang.t("Doğrulama kodu hatalı veya giriş adımının süresi doldu.", "The verification code is incorrect or the sign-in step has expired.",
            "Der Bestätigungscode ist falsch oder der Anmeldeschritt ist abgelaufen.");
        if (isBlank(request.twoFactorToken()) || isBlank(request.code()) || request.code().length() > 32) {
            return problem(HttpStatus.UNAUTHORIZED, failed);
        }

        return toResult(auth.completeTwoFactor(request.twoFactorToken(), request.code()), failed);
    }

    /**
     * Giriş sonucu => HTTP; v1'deki ToResult ile aynı: token veya 2FA challenge 200, silinmiş hesap 410, kilitli 423, diğer her şey 401.
     *
     * @param outcome Giriş sonucu
     * @param failedMessage Başarısızlıkta gösterilecek metin
     * @return HTTP yanıtı
     */
    private ResponseEntity<?> toResult(LoginOutcome outcome, String failedMessage) {
        if (outcome.token() != null) {
            return ResponseEntity.ok(outcome.token());
        }

        if (outcome.challenge() != null) {
            return ResponseEntity.ok(outcome.challenge());
        }

        if (outcome.deletedUserName() != null) {
            ProblemDetail problem = ProblemDetail.forStatusAndDetail(HttpStatus.GONE, Lang.t(
                "Bu hesap silinmiş. Aynı e-postayla kayıt olarak hesabını yeniden açabilirsin.",
                "This account has been deleted. Sign up again with the same e-mail to reopen it.",
                "Dieses Konto wurde gelöscht. Registriere dich mit derselben E-Mail-Adresse erneut, um es wieder zu öffnen."));
            problem.setProperty("accountDeleted", true);
            problem.setProperty("userName", outcome.deletedUserName());
            problem.setProperty("email", outcome.deletedEmail());

            return ResponseEntity.status(HttpStatus.GONE).body(problem);
        }

        if (outcome.lockedUntil() != null) {
            String at = HOUR_MINUTE.format(outcome.lockedUntil());

            return problem(HttpStatus.LOCKED, Lang.t(
                "Çok fazla hatalı deneme yapıldı. Hesap " + at + "'e kadar kilitlendi; sonra tekrar deneyin.",
                "Too many failed attempts. The account is locked until " + at + "; try again later.",
                "Zu viele Fehlversuche. Das Konto ist bis " + at + " gesperrt; versuche es danach erneut."));
        }

        return problem(HttpStatus.UNAUTHORIZED, failedMessage);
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
                Lang.t("Oturumun süresi doldu, tekrar giriş yapın.", "Your session has expired, please sign in again.",
                    "Deine Sitzung ist abgelaufen, bitte melde dich erneut an.")));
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
     * SMS ile şifre kurtarmanın 1. adımı; v1'deki POST /api/auth/phone-recovery.
     * E-posta aktif bir yöneticiye aitse ve numara kayıtlı doğrulanmış numarayla eşleşirse koda o numaraya gider; yanıt her durumda aynıdır (202).
     *
     * @param request E-posta ve numara
     * @return 202 (maskeli numara, son geçerlilik, kod uzunluğu) ya da 400
     */
    @PostMapping("/phone-recovery")
    public ResponseEntity<?> phoneRecovery(@RequestBody PhoneRecoveryRequest request) {
        String error = recoveryEmailError(request.email());
        if (error == null) {
            error = AdminResponses.required(request.phone(), 32, "Telefon", "Phone");
        }

        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        PhoneVerificationService.CodeSent sent = phones.startRecovery(request.email(), request.phone());
        if (sent == null) {
            return problem(HttpStatus.BAD_REQUEST, PhoneVerificationService.invalidPhoneMessage());
        }

        return ResponseEntity.status(HttpStatus.ACCEPTED).body(sent);
    }

    /**
     * SMS ile şifre kurtarmanın 2. adımı; v1'deki POST /api/auth/phone-recovery/verify.
     * Kod doğruysa şifre sıfırlama token'ı döner (POST /auth/reset-password ile kullanılır).
     *
     * @param request E-posta ve SMS kodu
     * @return { resetToken } ya da 400
     */
    @PostMapping("/phone-recovery/verify")
    public ResponseEntity<?> phoneRecoveryVerify(@RequestBody PhoneRecoveryVerifyRequest request) {
        String error = recoveryEmailError(request.email());
        if (error == null) {
            error = AdminResponses.required(request.code(), 16, "Kod", "Code");
        }

        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        PhoneVerificationService.RecoveryResult result = phones.verifyRecovery(request.email(), request.code());
        if (result.resetToken() == null) {
            return problem(HttpStatus.BAD_REQUEST, result.error());
        }

        return ResponseEntity.ok(new PhoneRecoveryResponse(result.resetToken()));
    }

    /**
     * V1'deki [Required, EmailAddress, MaxLength(256)].
     *
     * @param email E-posta
     * @return Hata metni; geçerliyse null
     */
    private static String recoveryEmailError(String email) {
        if (isBlank(email) || email.length() > 256 || !EMAIL.matcher(email.strip()).matches()) {
            return Lang.t("Geçerli bir e-posta adresi girin.", "Enter a valid e-mail address.");
        }

        return null;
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
            "The link is invalid or has expired. Request a new reset link.", "Der Link ist ungültig oder abgelaufen. Fordere einen neuen Link an.");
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
     * V1'deki GoogleLoginRequest.
     *
     * @param idToken Google Identity Services butonunun verdiği ID token
     */
    public record GoogleLoginRequest(String idToken) {
    }

    /**
     * V1'deki AuthConfigResponse.
     *
     * @param googleClientId Google Client ID; kapalıysa null
     * @param guestLoginEnabled Misafir girişi açık mı
     * @param defaultLang Dil seçilmemişse açılacak dil ("tr", "de", "en"); ülke bilinmiyorsa null (tarayıcı dili)
     * @param guestLeague Misafirin görebileceği lig ("Ülke / Lig")
     */
    public record AuthConfigResponse(String googleClientId, boolean guestLoginEnabled, String defaultLang, String guestLeague) {
    }

    /**
     * V1'deki TwoFactorLoginRequest.
     *
     * @param twoFactorToken Şifre adımının verdiği challenge token
     * @param code Authenticator kodu veya kurtarma kodu
     */
    public record TwoFactorLoginRequest(String twoFactorToken, String code) {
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
     * V1'deki PhoneRecoveryRequest.
     *
     * @param email Hesabın e-postası
     * @param phone Hesaptaki doğrulanmış numara
     */
    public record PhoneRecoveryRequest(String email, String phone) {
    }

    /**
     * V1'deki PhoneRecoveryVerifyRequest.
     *
     * @param email Hesabın e-postası
     * @param code SMS ile gelen kod
     */
    public record PhoneRecoveryVerifyRequest(String email, String code) {
    }

    /**
     * V1'deki PhoneRecoveryResponse.
     *
     * @param resetToken Tek kullanımlık şifre sıfırlama token'ı
     */
    public record PhoneRecoveryResponse(String resetToken) {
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