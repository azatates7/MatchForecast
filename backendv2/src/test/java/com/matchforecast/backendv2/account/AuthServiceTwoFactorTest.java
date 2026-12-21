package com.matchforecast.backendv2.account;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.anyList;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Instant;
import java.time.ZoneOffset;
import java.util.Base64;
import java.util.List;
import java.util.Optional;

import com.matchforecast.backendv2.config.AuthProperties;
import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.mail.MailService;
import com.matchforecast.backendv2.security.AccessTokenIssuer;
import com.matchforecast.backendv2.security.IdentityPasswordHasher;
import com.matchforecast.backendv2.settings.AppSettingsCrypto;
import org.junit.jupiter.api.Test;
import org.springframework.mock.env.MockEnvironment;
import org.springframework.test.util.ReflectionTestUtils;

/**
 * İki adımlı doğrulamalı giriş: şifre adımı challenge döner, token kodla verilir; hatalı kod kilit sayacına eklenir.
 */
class AuthServiceTwoFactorTest {

    private static final Instant NOW = Instant.parse("2026-12-21T10:00:00Z");
    private static final String KEY = Base64.getEncoder().encodeToString(new byte[32]);

    private final UserAccountRepository users = mock(UserAccountRepository.class);
    private final AccessResolver access = mock(AccessResolver.class);
    private final AccessTokenIssuer accessTokens = mock(AccessTokenIssuer.class);
    private final JwtProperties jwt = new JwtProperties("test-secret-key-that-is-long-enough-123456", "MatchForecast.Api", "MatchForecast.Client", 60, 30);
    private final TwoFactorService twoFactor = new TwoFactorService(jwt, new MockEnvironment().withProperty("AppSettings__EncryptionKey", KEY), "MatchForecast", 5);
    private final AuthService auth = new AuthService(users, mock(RefreshTokenRepository.class), access, accessTokens, jwt, new AuthProperties(2, 15),
        Clock.fixed(NOW, ZoneOffset.UTC), mock(PasswordResetTokenRepository.class), mock(MailService.class), "https://matchforecast.example/", 30, twoFactor);

    private byte[] secret;

    private UserAccount user() {
        UserAccount user = new UserAccount();
        ReflectionTestUtils.setField(user, "id", 42);
        ReflectionTestUtils.setField(user, "userName", "azat");
        ReflectionTestUtils.setField(user, "active", true);
        user.setPasswordHash(new IdentityPasswordHasher().hash("password-1"));
        twoFactor.setup(user);
        secret = Base64.getDecoder().decode(new AppSettingsCrypto(KEY).decrypt(user.getTwoFactorSecret()));
        twoFactor.enable(user, Totp.code(secret, Totp.stepAt(NOW.minusSeconds(30))), NOW.minusSeconds(30));
        when(users.findByUserName("azat")).thenReturn(Optional.of(user));
        when(users.findById(42)).thenReturn(Optional.of(user));
        when(access.roles(42)).thenReturn(List.of("User"));
        when(accessTokens.issue(eq(42), eq("azat"), anyList(), anyList())).thenReturn(new AccessTokenIssuer.IssuedToken("access", NOW.plusSeconds(3600)));

        return user;
    }

    @Test
    void passwordStepReturnsChallengeAndCodeReturnsToken() {
        UserAccount user = user();

        LoginOutcome first = auth.login("Azat", "password-1");
        assertThat(first.token()).isNull();
        assertThat(first.challenge()).isNotNull();
        assertThat(user.getLastLoginAt()).isNull();

        LoginOutcome second = auth.completeTwoFactor(first.challenge().twoFactorToken(), Totp.code(secret, Totp.stepAt(NOW)));
        assertThat(second.token()).isNotNull();
        assertThat(user.getLastLoginAt()).isEqualTo(NOW);
    }

    @Test
    void wrongCodesLockTheAccount() {
        UserAccount user = user();
        String token = auth.login("azat", "password-1").challenge().twoFactorToken();
        String wrong = "000000".equals(Totp.code(secret, Totp.stepAt(NOW))) ? "111111" : "000000";

        assertThat(auth.completeTwoFactor(token, wrong).lockedUntil()).isNull();
        assertThat(auth.completeTwoFactor(token, wrong).lockedUntil()).isNotNull();
        assertThat(user.getLockoutEndAt()).isAfter(NOW);
        assertThat(auth.completeTwoFactor("bad.token", Totp.code(secret, Totp.stepAt(NOW))).token()).isNull();
    }
}