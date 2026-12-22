package com.matchforecast.backendv2.web;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.account.AccessResolver;
import com.matchforecast.backendv2.account.AccountDeletion;
import com.matchforecast.backendv2.account.AuthService;
import com.matchforecast.backendv2.account.UserAccount;
import com.matchforecast.backendv2.account.UserAccountRepository;
import com.matchforecast.backendv2.admin.AdminGuard;
import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.security.V1JwtClaims;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * Giriş yapmış kullanıcının kendi bilgileri ("Hesabım"); v1'deki MeController ile aynı uçlar ve gövdeler.
 * - GET /me: kullanıcı adı, rol ve yetkiler token'dan; görünen ad, e-posta, açılış tarihi ve "2FA kurulmalı" bilgisi veritabanından. Misafir dahil her rol okuyabilir.
 * - POST /me/password: kendi şifresini değiştirir.
 * - DELETE /me: kendi hesabını siler (AccountDeletion); misafir ve son aktif Admin silinemez.
 * - GET /me/access: v2'ye özel tanı ucu; aynı kullanıcının DB'deki güncel rol ve yetkileri.
 */
@RestController
@RequestMapping("/api/v2")
public class MeController {

    private final UserAccountRepository users;
    private final AccessResolver access;
    private final AuthService auth;
    private final AccountDeletion deletion;
    private final AdminGuard adminGuard;
    private final JdbcClient jdbc;
    private final RateLimitProperties rateLimit;

    /**
     * @param users Kullanıcı deposu
     * @param access Rol / yetki çözücü
     * @param auth Şifre değiştirme
     * @param deletion Hesap silme
     * @param adminGuard Admin kontrolü ("2FA kurulmalı" uyarısı)
     * @param jdbc JDBC istemcisi
     * @param rateLimit Cloudflare ülke başlığına güvenilsin mi (misafirin ligi)
     */
    public MeController(UserAccountRepository users, AccessResolver access, AuthService auth, AccountDeletion deletion, AdminGuard adminGuard,
                        JdbcClient jdbc, RateLimitProperties rateLimit) {
        this.users = users;
        this.access = access;
        this.auth = auth;
        this.deletion = deletion;
        this.adminGuard = adminGuard;
        this.jdbc = jdbc;
        this.rateLimit = rateLimit;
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
            passwordError = Lang.t("Mevcut şifre hatalı.", "The current password is incorrect.", "Das aktuelle Passwort ist falsch.");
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
     * Kullanıcı bilgileri; v1'deki MeResponse ile aynı alanlar.
     * Misafir ortak hesap olduğu için e-postası, açılış tarihi ve şifre bilgisi dönmez; bunun yerine görebileceği lig döner.
     * Admin rolü 2FA kurulmadan token'a girmediği için "2FA kurulmalı" bilgisi veritabanından hesaplanır (doğrudan veya grup üzerinden Admin).
     *
     * @param jwt Doğrulanmış token
     * @param request İstek (misafirin ülkesi)
     * @return Kullanıcı bilgileri
     */
    @GetMapping("/me")
    public MeResponse me(@AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        List<String> roles = V1JwtClaims.roles(jwt);
        boolean guest = roles.contains(AccessResolver.GUEST_ROLE);
        Integer id = userId(jwt);
        UserRow row = id == null ? null : jdbc.sql("""
                select display_name, email, two_factor_enabled, created_at, password_hash is not null as has_password
                from matchforecast.users where id = :id
                """)
            .param("id", id)
            .query((rs, n) -> new UserRow(rs.getString("display_name"), rs.getString("email"), rs.getBoolean("two_factor_enabled"),
                rs.getObject("created_at", OffsetDateTime.class), rs.getBoolean("has_password")))
            .optional()
            .orElse(null);

        boolean member = row != null && !guest;
        String email = !member || row.email() == null || row.email().isBlank() ? null : row.email();
        boolean twoFactorRequired = row != null && !row.twoFactorEnabled() && adminGuard.isAdmin(id);
        String guestLeague = guest ? MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader()).key() : null;

        return new MeResponse(valueOr(jwt.getClaimAsString(V1JwtClaims.NAME), ""), row == null ? null : row.displayName(), roles,
            V1JwtClaims.permissions(jwt), email, twoFactorRequired, guestLeague,
            member && row.createdAt() != null ? row.createdAt().atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime() : null,
            member && row.hasPassword());
    }

    /**
     * Kendi hesabını siler (yumuşak silme); tüm oturumlar kapanır. Aynı e-postayla yeniden kayıt hesabı geri açar.
     *
     * @param jwt Doğrulanmış token
     * @return 204 ya da 400 ve hata metni (misafir, son aktif Admin)
     */
    @DeleteMapping("/me")
    public ResponseEntity<?> delete(@AuthenticationPrincipal Jwt jwt) {
        Integer id = userId(jwt);
        String error = id == null ? Lang.t("Hesap bulunamadı.", "Account not found.", "Konto nicht gefunden.") : deletion.delete(id);
        if (error != null) {
            return ResponseEntity.badRequest().body(ProblemDetail.forStatusAndDetail(HttpStatus.BAD_REQUEST, error));
        }

        return ResponseEntity.noContent().build();
    }

    /**
     * @param jwt Token
     * @return Kullanıcı id (sub); sayı değilse null
     */
    private static Integer userId(Jwt jwt) {
        try {
            return Integer.valueOf(jwt.getSubject());
        } catch (NumberFormatException ex) {
            return null;
        }
    }

    private static String valueOr(String value, String fallback) {
        return value == null ? fallback : value;
    }

    /**
     * @param displayName Görünen ad
     * @param email E-posta
     * @param twoFactorEnabled 2FA açık mı
     * @param createdAt Hesabın açılışı (yeniden açılmış hesapta yeniden kayıt anı)
     * @param hasPassword Şifresi var mı (yoksa yalnızca Google ile giriş)
     */
    private record UserRow(String displayName, String email, boolean twoFactorEnabled, OffsetDateTime createdAt, boolean hasPassword) {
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
     * V1'deki MeResponse.
     *
     * @param userName Kullanıcı adı (token)
     * @param displayName Görünen ad
     * @param roles Roller (token)
     * @param permissions Etkin yetkiler (token; yenilenince güncellenir)
     * @param email E-posta; misafirde ve e-postası olmayan hesapta null
     * @param twoFactorRequired Admin ama 2FA kapalı: yönetim yetkileri 2FA açılana kadar verilmez
     * @param guestLeague Misafirin görebileceği lig ("Turkey / Süper Lig"); misafir değilse null
     * @param createdAt Hesabın açılışı; misafirde null
     * @param hasPassword Şifresi var mı (yoksa yalnızca Google ile giriş; "Şifreyi değiştir" mevcut şifre sormaz)
     */
    public record MeResponse(String userName, String displayName, List<String> roles, List<String> permissions, String email,
                             boolean twoFactorRequired, String guestLeague, OffsetDateTime createdAt, boolean hasPassword) {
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