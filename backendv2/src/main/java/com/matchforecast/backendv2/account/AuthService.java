package com.matchforecast.backendv2.account;

import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.security.SecureRandom;
import java.time.Clock;
import java.time.Instant;
import java.time.format.DateTimeFormatter;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.Base64;
import java.util.HexFormat;
import java.util.List;
import java.util.Locale;
import java.util.Optional;

import com.matchforecast.backendv2.config.AuthProperties;
import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.mail.MailService;
import com.matchforecast.backendv2.models.response.auth.TokenResponse;
import com.matchforecast.backendv2.security.AccessTokenIssuer;
import com.matchforecast.backendv2.security.IdentityPasswordHasher;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;
import org.springframework.web.util.HtmlUtils;

/**
 * Kullanıcı adı + şifre ile giriş, refresh token yenileme ve çıkış; v1'deki AuthService ile aynı kurallar ve aynı tablolar.
 * - Kullanıcı yoksa da sahte bir hash doğrulanır: yanıt süresinden kullanıcı adının var olup olmadığı anlaşılmasın.
 * - Art arda hatalı şifrede hesap kilitlenir (Auth__MaxFailedLoginAttempts, Auth__LockoutMinutes); kilitliyken doğru şifre de kabul edilmez.
 * - Refresh token tek kullanımlıktır; iptal edilmiş token tekrar gelirse kullanıcının tüm oturumları kapatılır (misafir hesabı hariç).
 * - İki adımlı doğrulama açıksa şifre doğru olduğunda token yerine kısa ömürlü challenge döner; token completeTwoFactor'da kodla verilir. Şifre adımı sayacı sıfırlamaz: aksi halde şifreyi bilen biri her seferinde sayacı sıfırlayıp kod denemeye devam edebilirdi.
 * - Şifre sıfırlama (e-postayla tek kullanımlık bağlantı) ve şifre değiştirme v1'deki kurallarla; ikisi de kullanıcının tüm oturumlarını kapatır.
 */
@Service
public class AuthService {

    private static final Log LOG = LogFactory.getLog(AuthService.class);
    private static final SecureRandom RANDOM = new SecureRandom();

    private final UserAccountRepository users;
    private final RefreshTokenRepository refreshTokens;
    private final AccessResolver access;
    private final AccessTokenIssuer accessTokens;
    private final IdentityPasswordHasher hasher;
    private final JwtProperties jwtProperties;
    private final AuthProperties authProperties;
    private final Clock clock;
    private final PasswordResetTokenRepository resetTokens;
    private final MailService mail;
    private final String passwordResetUrl;
    private final int passwordResetTokenMinutes;
    private final String dummyPasswordHash;
    private final TwoFactorService twoFactor;

    /**
     * Şifre değiştirme sonucu: başarılıysa bu oturum için yeni token'lar, değilse kullanıcıya gösterilecek metin.
     *
     * @param token Yeni token'lar; hata varsa null
     * @param error Hata metni; başarılıysa null
     */
    public record PasswordChange(TokenResponse token, String error) {
    }

    /**
     * @param users Kullanıcı deposu
     * @param refreshTokens Refresh token deposu
     * @param access Rol / yetki çözücü
     * @param accessTokens Access token üretici
     * @param jwtProperties JWT ayarları
     * @param authProperties Giriş ayarları
     * @param clock Saat
     * @param resetTokens Şifre sıfırlama token deposu
     * @param mail E-posta gönderimi
     * @param passwordResetUrl Sıfırlama bağlantısının adresi (frontend)
     * @param passwordResetTokenMinutes Sıfırlama bağlantısının geçerlilik süresi (dakika)
     * @param twoFactor İki adımlı doğrulama
     */
    public AuthService(UserAccountRepository users, RefreshTokenRepository refreshTokens, AccessResolver access,
                       AccessTokenIssuer accessTokens, JwtProperties jwtProperties, AuthProperties authProperties, Clock clock,
                       PasswordResetTokenRepository resetTokens, MailService mail,
                       @Value("${matchforecast.auth.password-reset-url:http://localhost:4200/}") String passwordResetUrl,
                       @Value("${matchforecast.auth.password-reset-token-minutes:30}") int passwordResetTokenMinutes,
                       TwoFactorService twoFactor) {
        this.users = users;
        this.refreshTokens = refreshTokens;
        this.access = access;
        this.accessTokens = accessTokens;
        this.hasher = new IdentityPasswordHasher();
        this.jwtProperties = jwtProperties;
        this.authProperties = authProperties;
        this.clock = clock;
        this.resetTokens = resetTokens;
        this.mail = mail;
        this.passwordResetUrl = passwordResetUrl;
        this.passwordResetTokenMinutes = passwordResetTokenMinutes;
        this.dummyPasswordHash = hasher.hash("dummy-password");
        this.twoFactor = twoFactor;
    }

    /**
     * Kullanıcı adı ve şifreyle giriş.
     *
     * @param userName Kullanıcı adı (büyük / küçük harf fark etmez)
     * @param password Şifre
     * @return Giriş sonucu
     */
    @Transactional
    public LoginOutcome login(String userName, String password) {
        Optional<UserAccount> found = users.findByUserName(userName.trim().toLowerCase(Locale.ROOT));
        if (found.isEmpty() || found.get().getPasswordHash() == null) {
            hasher.verify(dummyPasswordHash, password);

            return LoginOutcome.failed();
        }

        UserAccount user = found.get();
        Instant now = clock.instant();

        // Kilitliyken şifre denenmez (doğru şifre de kilidi açmaz); süre farkı olmasın diye yine bir doğrulama yapılır.
        if (user.getLockoutEndAt() != null && user.getLockoutEndAt().isAfter(now)) {
            hasher.verify(dummyPasswordHash, password);

            return LoginOutcome.locked(user.getLockoutEndAt());
        }

        IdentityPasswordHasher.Result result = hasher.verify(user.getPasswordHash(), password);
        if (result == IdentityPasswordHasher.Result.FAILED) {
            return registerFailure(user, now);
        }

        if (!user.isActive()) {
            return LoginOutcome.failed();
        }

        if (user.isDeleted()) {
            return LoginOutcome.deleted(user.getUserName(), user.getEmail());
        }

        // Hash eski algoritma / düşük iterasyonla üretildiyse şifre yeni ayarlarla tekrar hash'lenir (v1 de okuyabilir).
        if (result == IdentityPasswordHasher.Result.SUCCESS_REHASH_NEEDED) {
            user.setPasswordHash(hasher.hash(password));
        }

        // V1'deki gibi şifre adımı kilitleme sayacını sıfırlamaz; sayaç kod doğrulanınca sıfırlanır.
        if (user.isTwoFactorEnabled()) {
            return LoginOutcome.twoFactor(twoFactor.createChallenge(user, now));
        }

        user.setFailedLoginCount(0);
        user.setLockoutEndAt(null);
        user.setLastLoginAt(now);

        return LoginOutcome.success(issueTokens(user, now, null));
    }

    /**
     * Giriş ikinci adımı: challenge token + authenticator kodu (veya kurtarma kodu); v1'deki CompleteTwoFactorAsync.
     * Hatalı kod da kilitleme sayacına eklenir. Challenge geçersiz ya da süresi dolmuşsa başarısız (kullanıcı şifre adımına döner).
     *
     * @param twoFactorToken Şifre adımının verdiği challenge token
     * @param code Authenticator kodu veya kurtarma kodu
     * @return Giriş sonucu
     */
    @Transactional
    public LoginOutcome completeTwoFactor(String twoFactorToken, String code) {
        Instant now = clock.instant();
        Integer userId = twoFactor.readChallenge(twoFactorToken, now);
        if (userId == null) {
            return LoginOutcome.failed();
        }

        UserAccount user = users.findById(userId).orElse(null);
        if (user == null || !user.isActive() || user.isDeleted() || !user.isTwoFactorEnabled()) {
            return LoginOutcome.failed();
        }

        if (user.getLockoutEndAt() != null && user.getLockoutEndAt().isAfter(now)) {
            return LoginOutcome.locked(user.getLockoutEndAt());
        }

        if (!twoFactor.verifyCode(user, code, now, true)) {
            return registerFailure(user, now);
        }

        user.setFailedLoginCount(0);
        user.setLockoutEndAt(null);
        user.setLastLoginAt(now);

        return LoginOutcome.success(issueTokens(user, now, null));
    }

    /**
     * Refresh token ile yeni token çifti; gönderilen token geçersiz olur.
     *
     * @param refreshToken Ham refresh token
     * @return Yeni token'lar; geçersizse boş
     */
    @Transactional
    public Optional<TokenResponse> refresh(String refreshToken) {
        Optional<RefreshToken> found = refreshTokens.findByTokenHash(hash(refreshToken));
        if (found.isEmpty()) {
            return Optional.empty();
        }

        RefreshToken stored = found.get();
        Instant now = clock.instant();
        if (stored.getRevokedAt() != null) {
            // Misafir hesabı herkesin paylaştığı tek hesap: toplu iptal o an girişli tüm misafirleri düşürürdü.
            if (access.hasDirectRole(stored.getUserId(), AccessResolver.GUEST_ROLE)) {
                LOG.info("Revoked refresh token reused on the guest account; only this request was rejected.");

                return Optional.empty();
            }

            LOG.warn("Revoked refresh token reused; revoking all sessions of user " + stored.getUserId() + ".");
            revokeAll(stored.getUserId(), now);

            return Optional.empty();
        }

        UserAccount user = users.findById(stored.getUserId()).orElse(null);
        if (!stored.getExpiresAt().isAfter(now) || user == null || !user.isActive() || user.isDeleted()) {
            return Optional.empty();
        }

        stored.setRevokedAt(now);

        return Optional.of(issueTokens(user, now, stored));
    }

    /**
     * Çıkış: refresh token iptal edilir. Token bulunamasa da hata verilmez (çağırana bilgi sızmasın).
     *
     * @param refreshToken Ham refresh token
     */
    @Transactional
    public void revoke(String refreshToken) {
        refreshTokens.findByTokenHash(hash(refreshToken))
            .filter(stored -> stored.getRevokedAt() == null)
            .ifPresent(stored -> stored.setRevokedAt(clock.instant()));
    }

    /**
     * Kayıt tamamlanınca giriş: kullanıcı için token üretir (son giriş zamanı güncellenir).
     *
     * @param userId Yeni açılan ya da geri açılan kullanıcı
     * @return Token'lar
     */
    @Transactional
    public TokenResponse signIn(int userId) {
        UserAccount user = users.findById(userId).orElseThrow(() -> new IllegalStateException("User " + userId + " not found after sign-up."));
        Instant now = clock.instant();
        user.setLastLoginAt(now);

        return issueTokens(user, now, null);
    }

    /**
     * İlk adım (Google) geçildi: 2FA açıksa challenge, değilse token; v1'deki FirstFactorPassedAsync.
     * Google girişi şifre kilidine takılmaz (şifre denemesi değil), ama 2FA açıksa kod yine istenir.
     *
     * @param userId Kullanıcı (aktif ve silinmemiş olduğu çağıranca kontrol edilmiştir)
     * @return Giriş sonucu
     */
    @Transactional
    public LoginOutcome firstFactorPassed(int userId) {
        UserAccount user = users.findById(userId).orElseThrow(() -> new IllegalStateException("User " + userId + " not found after sign-in."));
        Instant now = clock.instant();
        if (user.isTwoFactorEnabled()) {
            return LoginOutcome.twoFactor(twoFactor.createChallenge(user, now));
        }

        user.setFailedLoginCount(0);
        user.setLockoutEndAt(null);
        user.setLastLoginAt(now);

        return LoginOutcome.success(issueTokens(user, now, null));
    }

    /**
     * Şifresiz misafir girişi ("Misafir olarak devam et"); v1'deki GuestLoginAsync.
     * Herkes aynı misafir hesabını kullanır; kısıtlar API'de Guest rolüne göre uygulanır (MatchAccess).
     *
     * @return Token'lar; misafir hesabı yoksa boş
     */
    @Transactional
    public Optional<TokenResponse> guestLogin() {
        Optional<UserAccount> guest = access.guestUserId().flatMap(users::findById);
        if (guest.isEmpty()) {
            return Optional.empty();
        }

        Instant now = clock.instant();
        guest.get().setLastLoginAt(now);

        return Optional.of(issueTokens(guest.get(), now, null));
    }

    /**
     * @return Misafir girişi açık mı (misafir hesabı var mı)
     */
    public boolean isGuestLoginEnabled() {
        return access.guestUserId().isPresent();
    }

    /**
     * "Şifremi unuttum": e-postaya tek kullanımlık sıfırlama bağlantısı gönderir; v1'deki RequestPasswordResetAsync.
     * Her durumda aynı şekilde döner (e-posta kayıtlı olsun olmasın): yanıttan hangi e-postaların kayıtlı olduğu anlaşılmasın.
     * E-posta arka planda gönderilir; SMTP süresi yanıt süresine yansıyıp aynı bilgiyi sızdırmasın. Dil, isteği yapan sayfanın dilidir.
     *
     * @param email E-posta
     */
    @Transactional
    public void requestPasswordReset(String email) {
        Optional<UserAccount> found = users.findByEmail(email.trim().toLowerCase(Locale.ROOT))
            .filter(user -> user.isActive() && !user.isDeleted());
        if (found.isEmpty()) {
            return;
        }

        UserAccount user = found.get();
        String rawToken = createPasswordResetToken(user.getId());

        String base = passwordResetUrl.endsWith("/") ? passwordResetUrl.substring(0, passwordResetUrl.length() - 1) : passwordResetUrl;
        String link = base + "/?resetToken=" + URLEncoder.encode(rawToken, StandardCharsets.UTF_8) + "&lang=" + Lang.code();
        String name = HtmlUtils.htmlEscape(user.getDisplayName() != null ? user.getDisplayName() : user.getUserName());
        String href = HtmlUtils.htmlEscape(link);
        int minutes = passwordResetTokenMinutes;
        String subject = Lang.t("Maç Analiz şifre sıfırlama", "Match Forecast password reset", "Spielanalyse Passwort zurücksetzen");
        String body = Lang.t(
            "<p>Merhaba " + name + ",</p>\n"
                + "<p>Maç Analiz şifreni sıfırlamak için aşağıdaki bağlantıya tıkla. Bağlantı " + minutes + " dakika geçerli ve tek kullanımlıktır.</p>\n"
                + "<p><a href=\"" + href + "\">Şifremi sıfırla</a></p>\n"
                + "<p>Bu isteği sen yapmadıysan bu e-postayı yok sayabilirsin; şifren değişmez.</p>",
            "<p>Hello " + name + ",</p>\n"
                + "<p>Click the link below to reset your Match Forecast password. The link is valid for " + minutes + " minutes and can be used once.</p>\n"
                + "<p><a href=\"" + href + "\">Reset my password</a></p>\n"
                + "<p>If you did not request this, you can ignore this e-mail; your password will not change.</p>",
            "<p>Hallo " + name + ",</p>\n"
                + "<p>klicke auf den folgenden Link, um dein Spielanalyse-Passwort zurückzusetzen. Der Link ist " + minutes
                + " Minuten gültig und nur einmal verwendbar.</p>\n"
                + "<p><a href=\"" + href + "\">Passwort zurücksetzen</a></p>\n"
                + "<p>Wenn du das nicht angefordert hast, kannst du diese E-Mail ignorieren; dein Passwort bleibt unverändert.</p>");

        mail.sendInBackground(List.of(user.getEmail()), subject, body, "Password reset e-mail for user " + user.getId());
    }

    /**
     * Tek kullanımlık şifre sıfırlama token'ı üretir ve hash'ini kaydeder; v1'deki CreatePasswordResetTokenAsync.
     * E-postadaki bağlantı ve SMS ile kurtarma (PhoneVerificationService) aynı token'ı kullanır; POST /auth/reset-password ile tüketilir.
     *
     * @param userId Kullanıcı id
     * @return Ham token (yalnızca kullanıcıya verilir, saklanmaz)
     */
    @Transactional
    public String createPasswordResetToken(int userId) {
        Instant now = clock.instant();
        String rawToken = newToken();
        resetTokens.save(new PasswordResetToken(userId, hash(rawToken), now.plus(passwordResetTokenMinutes, ChronoUnit.MINUTES), now));

        return rawToken;
    }

    /**
     * E-postadaki bağlantının token'ı ile yeni şifre; v1'deki ResetPasswordAsync.
     * Başarılıysa bekleyen tüm sıfırlama bağlantıları ve açık oturumlar geçersiz olur.
     *
     * @param token Ham sıfırlama token'ı
     * @param newPassword Yeni şifre
     * @return Token geçerliyse true
     */
    @Transactional
    public boolean resetPassword(String token, String newPassword) {
        Instant now = clock.instant();
        Optional<PasswordResetToken> reset = resetTokens.findByTokenHash(hash(token))
            .filter(found -> found.getUsedAt() == null && found.getExpiresAt().isAfter(now));
        Optional<UserAccount> user = reset.flatMap(found -> users.findById(found.getUserId()))
            .filter(found -> found.isActive() && !found.isDeleted());
        if (user.isEmpty()) {
            return false;
        }

        user.get().setPasswordHash(hasher.hash(newPassword));
        user.get().setUpdatedAt(now);
        resetTokens.findByUserIdAndUsedAtIsNull(user.get().getId()).forEach(pending -> pending.setUsedAt(now));
        revokeAll(user.get().getId(), now);

        return true;
    }

    /**
     * Kullanıcının kendi şifresini değiştirmesi; v1'deki ChangePasswordAsync.
     * - Şifresi olan hesapta mevcut şifre doğrulanır; hatalı deneme giriş kilidi sayacına eklenir (şifre denemeye karşı).
     * - Şifresi olmayan hesap (yalnızca Google ile giriş) mevcut şifre olmadan şifre belirler.
     * - Diğer tüm oturumlar kapanır ve bekleyen sıfırlama bağlantıları geçersiz olur; bu oturum için yeni token döner.
     *
     * @param userId İsteği yapan kullanıcı
     * @param currentPassword Mevcut şifre (şifresi olmayan hesapta yok sayılır)
     * @param newPassword Yeni şifre
     * @return Yeni token'lar ya da hata metni
     */
    @Transactional
    public PasswordChange changePassword(int userId, String currentPassword, String newPassword) {
        Optional<UserAccount> found = users.findById(userId).filter(user -> user.isActive() && !user.isDeleted());
        if (found.isEmpty()) {
            return new PasswordChange(null, Lang.t("Hesap bulunamadı.", "Account not found.", "Konto nicht gefunden."));
        }

        if (access.hasDirectRole(userId, AccessResolver.GUEST_ROLE)) {
            return new PasswordChange(null, Lang.t("Misafir hesabının şifresi değiştirilemez.", "The guest account's password cannot be changed."));
        }

        UserAccount user = found.get();
        Instant now = clock.instant();
        if (user.getLockoutEndAt() != null && user.getLockoutEndAt().isAfter(now)) {
            String at = DateTimeFormatter.ofPattern("HH:mm").withZone(TokenResponse.ISTANBUL).format(user.getLockoutEndAt());

            return new PasswordChange(null, Lang.t("Çok fazla hatalı deneme yapıldı. " + at + "'e kadar tekrar deneyemezsin.",
                "Too many failed attempts. Try again after " + at + ".", "Zu viele Fehlversuche. Versuche es nach " + at + " erneut."));
        }

        if (user.getPasswordHash() != null
            && hasher.verify(user.getPasswordHash(), currentPassword == null ? "" : currentPassword) == IdentityPasswordHasher.Result.FAILED) {
            registerFailure(user, now);

            return new PasswordChange(null, Lang.t("Mevcut şifre hatalı.", "The current password is incorrect.", "Das aktuelle Passwort ist falsch."));
        }

        user.setPasswordHash(hasher.hash(newPassword));
        user.setUpdatedAt(now);
        user.setFailedLoginCount(0);
        user.setLockoutEndAt(null);
        resetTokens.findByUserIdAndUsedAtIsNull(userId).forEach(pending -> pending.setUsedAt(now));
        revokeAll(userId, now);
        LOG.info("Password changed by its owner. UserId: " + userId);

        return new PasswordChange(issueTokens(user, now, null), null);
    }

    /**
     * Hatalı şifre: sayaç artar; sınıra ulaşınca hesap kilitlenir ve sayaç sıfırlanır.
     *
     * @param user Kullanıcı
     * @param now Şu an
     * @return Başarısız veya kilitli sonucu
     */
    private LoginOutcome registerFailure(UserAccount user, Instant now) {
        if (authProperties.maxFailedLoginAttempts() <= 0 || authProperties.lockoutMinutes() <= 0) {
            return LoginOutcome.failed();
        }

        user.setFailedLoginCount(user.getFailedLoginCount() + 1);
        if (user.getFailedLoginCount() >= authProperties.maxFailedLoginAttempts()) {
            Instant lockedUntil = now.plus(authProperties.lockoutMinutes(), ChronoUnit.MINUTES);
            user.setLockoutEndAt(lockedUntil);
            user.setFailedLoginCount(0);
            LOG.warn("User " + user.getId() + " locked out until " + lockedUntil + " after failed sign-in attempts.");

            return LoginOutcome.locked(lockedUntil);
        }

        return LoginOutcome.failed();
    }

    /**
     * Kullanıcının iptal edilmemiş tüm refresh token'larını iptal eder.
     *
     * @param userId Kullanıcı id
     * @param now Şu an
     */
    private void revokeAll(int userId, Instant now) {
        refreshTokens.findByUserIdAndRevokedAtIsNull(userId).forEach(token -> token.setRevokedAt(now));
    }

    /**
     * Access + refresh token üretir; v1'deki IssueTokensAsync ile aynı kural.
     * Admin için 2FA zorunlu: 2FA'sı kapalı Admin'in token'ına Admin rolü ve hiçbir yetki yazılmaz.
     *
     * @param user Kullanıcı
     * @param now Şu an
     * @param replaced Yenilemede yerine geçilen eski token (yoksa null)
     * @return Token yanıtı
     */
    private TokenResponse issueTokens(UserAccount user, Instant now, RefreshToken replaced) {
        List<String> roles = new ArrayList<>(access.roles(user.getId()));
        List<String> permissions = access.permissions(user.getId(), roles);
        if (!user.isTwoFactorEnabled() && roles.remove(AccessResolver.ADMIN_ROLE)) {
            permissions = List.of();
        }

        AccessTokenIssuer.IssuedToken accessToken = accessTokens.issue(user.getId(), user.getUserName(), roles, permissions);

        String rawRefreshToken = newToken();
        Instant refreshExpiresAt = now.plus(jwtProperties.refreshTokenExpiryDays(), ChronoUnit.DAYS);
        RefreshToken refresh = new RefreshToken(user.getId(), hash(rawRefreshToken), refreshExpiresAt, now);
        refreshTokens.save(refresh);

        if (replaced != null) {
            replaced.setReplacedByTokenHash(refresh.getTokenHash());
        }

        return TokenResponse.of(accessToken.value(), accessToken.expiresAt(), rawRefreshToken, refreshExpiresAt);
    }

    /**
     * 64 byte kriptografik rastgele değer, base64url (dolgu yok); v1'deki Base64Url.EncodeToString ile aynı.
     *
     * @return Ham refresh token
     */
    private static String newToken() {
        byte[] bytes = new byte[64];
        RANDOM.nextBytes(bytes);

        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes);
    }

    /**
     * SHA-256, küçük harf hex; v1'deki Hash() ile aynı.
     *
     * @param token Ham token
     * @return Hash
     */
    static String hash(String token) {
        try {
            byte[] digest = MessageDigest.getInstance("SHA-256").digest(token.getBytes(StandardCharsets.UTF_8));

            return HexFormat.of().formatHex(digest);
        } catch (NoSuchAlgorithmException ex) {
            throw new IllegalStateException(ex);
        }
    }
}