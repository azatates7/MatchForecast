package com.matchforecast.backendv2.account;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.security.SecureRandom;
import java.time.Clock;
import java.time.Instant;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.Base64;
import java.util.HexFormat;
import java.util.List;
import java.util.Locale;
import java.util.Optional;

import com.matchforecast.backendv2.config.AuthProperties;
import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.security.AccessTokenIssuer;
import com.matchforecast.backendv2.security.IdentityPasswordHasher;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Kullanıcı adı + şifre ile giriş, refresh token yenileme ve çıkış; v1'deki AuthService ile aynı kurallar ve aynı tablolar.
 * - Kullanıcı yoksa da sahte bir hash doğrulanır: yanıt süresinden kullanıcı adının var olup olmadığı anlaşılmasın.
 * - Art arda hatalı şifrede hesap kilitlenir (Auth__MaxFailedLoginAttempts, Auth__LockoutMinutes); kilitliyken doğru şifre de kabul edilmez.
 * - Refresh token tek kullanımlıktır; iptal edilmiş token tekrar gelirse kullanıcının tüm oturumları kapatılır (misafir hesabı hariç).
 * - İki adımlı doğrulaması açık hesaplar şimdilik v2'den giriş yapamaz; 2FA adımı v1'dedir.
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
    private final String dummyPasswordHash;

    /**
     * @param users Kullanıcı deposu
     * @param refreshTokens Refresh token deposu
     * @param access Rol / yetki çözücü
     * @param accessTokens Access token üretici
     * @param jwtProperties JWT ayarları
     * @param authProperties Giriş ayarları
     * @param clock Saat
     */
    public AuthService(UserAccountRepository users, RefreshTokenRepository refreshTokens, AccessResolver access,
                       AccessTokenIssuer accessTokens, JwtProperties jwtProperties, AuthProperties authProperties, Clock clock) {
        this.users = users;
        this.refreshTokens = refreshTokens;
        this.access = access;
        this.accessTokens = accessTokens;
        this.hasher = new IdentityPasswordHasher();
        this.jwtProperties = jwtProperties;
        this.authProperties = authProperties;
        this.clock = clock;
        this.dummyPasswordHash = hasher.hash("dummy-password");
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

        // V1'deki gibi şifre adımı kilitleme sayacını sıfırlamaz; 2FA kodu v1'de girilir.
        if (user.isTwoFactorEnabled()) {
            return LoginOutcome.needsTwoFactor();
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