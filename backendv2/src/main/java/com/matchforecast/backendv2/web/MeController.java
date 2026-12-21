package com.matchforecast.backendv2.web;

import java.util.List;

import com.matchforecast.backendv2.account.AccessResolver;
import com.matchforecast.backendv2.account.AuthService;
import com.matchforecast.backendv2.account.UserAccount;
import com.matchforecast.backendv2.account.UserAccountRepository;
import com.matchforecast.backendv2.security.V1JwtClaims;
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
 * Token sahibinin bilgileri.
 * /me token'dan okur (DB'ye gitmez); /me/access aynı kullanıcıyı Supabase'ten okur ve rolleri v1'in kuralıyla yeniden hesaplar.
 * /me/password kendi şifresini değiştirir (v1'deki POST /api/me/password).
 */
@RestController
@RequestMapping("/api/v2")
public class MeController {

    private final UserAccountRepository users;
    private final AccessResolver access;
    private final AuthService auth;

    /**
     * @param users Kullanıcı deposu
     * @param access Rol / yetki çözücü
     * @param auth Şifre değiştirme
     */
    public MeController(UserAccountRepository users, AccessResolver access, AuthService auth) {
        this.users = users;
        this.access = access;
        this.auth = auth;
    }

    /**
     * Kendi şifresini değiştirir: diğer oturumlar kapanır, bu oturum için yeni token döner.
     * Şifresi olan hesapta mevcut şifre gerekir; yalnızca Google ile giren hesap mevcut şifre olmadan şifre belirler.
     * Hatalı mevcut şifre giriş kilidi sayacına eklenir ve IP başına istek sınırı uygulanır.
     *
     * @param jwt Doğrulanmış token
     * @param request Mevcut ve yeni şifre
     * @return Yeni token çifti ya da 400 ve hata metni
     */
    @PostMapping("/me/password")
    public ResponseEntity<?> changePassword(@AuthenticationPrincipal Jwt jwt, @RequestBody ChangePasswordRequest request) {
        String passwordError = AuthController.passwordError(request.newPassword());
        if (passwordError == null && request.currentPassword() != null && request.currentPassword().length() > 128) {
            passwordError = Lang.t("Mevcut şifre hatalı.", "The current password is incorrect.");
        }

        if (passwordError != null) {
            return ResponseEntity.badRequest().body(ProblemDetail.forStatusAndDetail(HttpStatus.BAD_REQUEST, passwordError));
        }

        AuthService.PasswordChange result = auth.changePassword(Integer.parseInt(jwt.getSubject()), request.currentPassword(),
            request.newPassword());
        if (result.token() == null) {
            return ResponseEntity.badRequest().body(ProblemDetail.forStatusAndDetail(HttpStatus.BAD_REQUEST, result.error()));
        }

        return ResponseEntity.ok(result.token());
    }

    /**
     * Token sahibinin id, kullanıcı adı, rol ve yetkileri.
     *
     * @param jwt Doğrulanmış token
     * @return Kullanıcı özeti
     */
    @GetMapping("/me")
    public MeResponse me(@AuthenticationPrincipal Jwt jwt) {
        return new MeResponse(
            jwt.getSubject(),
            jwt.getClaimAsString(V1JwtClaims.NAME),
            V1JwtClaims.roles(jwt),
            V1JwtClaims.permissions(jwt),
            jwt.hasClaim(V1JwtClaims.TWO_FACTOR));
    }

    /**
     * Aynı kullanıcının DB'deki güncel rol ve yetkileri; token'dakiyle karşılaştırmak için.
     * Kullanıcı silinmiş ya da bulunamıyorsa 404.
     *
     * @param jwt Doğrulanmış token
     * @return DB'deki kullanıcı ve etkin yetkileri
     */
    @GetMapping("/me/access")
    public ResponseEntity<AccessResponse> myAccess(@AuthenticationPrincipal Jwt jwt) {
        UserAccount user = users.findById(Integer.valueOf(jwt.getSubject())).orElse(null);
        if (user == null || user.isDeleted()) {
            return ResponseEntity.notFound().build();
        }

        List<String> roles = access.roles(user.getId());

        return ResponseEntity.ok(new AccessResponse(
            user.getId(), user.getUserName(), user.getEmail(), user.isActive(), user.isTwoFactorEnabled(),
            roles, access.permissions(user.getId(), roles)));
    }

    /**
     * Token'dan okunan kullanıcı özeti.
     *
     * @param id Kullanıcı id (sub)
     * @param userName Kullanıcı adı (unique_name)
     * @param roles Roller
     * @param permissions Yetki anahtarları
     * @param twoFactor Token 2FA kuralıyla mı üretildi (mfa)
     */
    public record MeResponse(String id, String userName, List<String> roles, List<String> permissions, boolean twoFactor) {
    }

    /**
     * DB'den okunan kullanıcı ve etkin yetkileri.
     *
     * @param id Kullanıcı id
     * @param userName Kullanıcı adı
     * @param email E-posta
     * @param active Hesap aktif mi
     * @param twoFactorEnabled İki adımlı doğrulama açık mı
     * @param roles Etkin roller
     * @param permissions Etkin yetkiler
     */
    public record AccessResponse(int id, String userName, String email, boolean active, boolean twoFactorEnabled,
                                 List<String> roles, List<String> permissions) {
    }

    /**
     * V1'deki ChangePasswordRequest; alan adları aynı.
     *
     * @param currentPassword Mevcut şifre (şifresi olmayan hesapta boş)
     * @param newPassword Yeni şifre
     */
    public record ChangePasswordRequest(String currentPassword, String newPassword) {
    }
}