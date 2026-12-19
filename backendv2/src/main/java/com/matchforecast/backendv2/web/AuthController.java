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
 * Henüz yok: hız sınırı (v1'de IP başına), 2FA ikinci adımı, misafir / Google girişi, kayıt ve şifre sıfırlama.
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
}