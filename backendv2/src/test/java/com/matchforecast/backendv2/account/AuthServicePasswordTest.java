package com.matchforecast.backendv2.account;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.ArgumentMatchers.anyList;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Instant;
import java.time.ZoneOffset;
import java.time.temporal.ChronoUnit;
import java.util.List;
import java.util.Optional;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import com.matchforecast.backendv2.config.AuthProperties;
import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.mail.MailService;
import com.matchforecast.backendv2.security.AccessTokenIssuer;
import com.matchforecast.backendv2.security.IdentityPasswordHasher;
import org.junit.jupiter.api.Test;
import org.mockito.ArgumentCaptor;
import org.springframework.mock.web.MockHttpServletRequest;
import org.springframework.test.util.ReflectionTestUtils;
import org.springframework.web.context.request.RequestContextHolder;
import org.springframework.web.context.request.ServletRequestAttributes;

/**
 * Şifre sıfırlama ve değiştirme; depolar, e-posta ve token üretimi taklit edilir.
 */
class AuthServicePasswordTest {

    private static final Instant NOW = Instant.parse("2026-12-20T10:00:00Z");

    private final UserAccountRepository users = mock(UserAccountRepository.class);
    private final RefreshTokenRepository refreshTokens = mock(RefreshTokenRepository.class);
    private final PasswordResetTokenRepository resetTokens = mock(PasswordResetTokenRepository.class);
    private final AccessResolver access = mock(AccessResolver.class);
    private final AccessTokenIssuer accessTokens = mock(AccessTokenIssuer.class);
    private final MailService mail = mock(MailService.class);
    private final IdentityPasswordHasher hasher = new IdentityPasswordHasher();
    private final AuthService auth = new AuthService(users, refreshTokens, access, accessTokens,
        new JwtProperties("secret", "MatchForecast.Api", "MatchForecast.Client", 60, 30), new AuthProperties(5, 15),
        Clock.fixed(NOW, ZoneOffset.UTC), resetTokens, mail, "https://matchforecast.example/", 30, mock(TwoFactorService.class));

    private UserAccount user(String password) {
        UserAccount user = new UserAccount();
        ReflectionTestUtils.setField(user, "id", 42);
        ReflectionTestUtils.setField(user, "userName", "azat");
        ReflectionTestUtils.setField(user, "email", "azat@example.com");
        ReflectionTestUtils.setField(user, "active", true);
        user.setPasswordHash(password == null ? null : hasher.hash(password));
        when(users.findById(42)).thenReturn(Optional.of(user));
        when(users.findByEmail("azat@example.com")).thenReturn(Optional.of(user));

        return user;
    }

    @Test
    void unknownEmailSendsNothing() {
        when(users.findByEmail(anyString())).thenReturn(Optional.empty());

        auth.requestPasswordReset("nobody@example.com");

        verify(resetTokens, never()).save(any());
        verify(mail, never()).sendInBackground(anyList(), anyString(), anyString(), anyString());
    }

    @Test
    void resetEmailCarriesTokenWhoseHashIsStored() {
        user("old-password");

        auth.requestPasswordReset("  Azat@Example.com ");

        ArgumentCaptor<PasswordResetToken> saved = ArgumentCaptor.forClass(PasswordResetToken.class);
        verify(resetTokens).save(saved.capture());
        assertThat(saved.getValue().getExpiresAt()).isEqualTo(NOW.plus(30, ChronoUnit.MINUTES));

        ArgumentCaptor<String> body = ArgumentCaptor.forClass(String.class);
        verify(mail).sendInBackground(eq(List.of("azat@example.com")), eq("Maç Analiz şifre sıfırlama"), body.capture(), anyString());
        Matcher link = Pattern.compile("https://matchforecast\\.example/\\?resetToken=([A-Za-z0-9_-]+)&amp;lang=tr").matcher(body.getValue());
        assertThat(link.find()).isTrue();
        assertThat(AuthService.hash(link.group(1))).isEqualTo(saved.getValue().getTokenHash());
    }

    @Test
    void resetEmailIsGermanForGermanPage() {
        user("old-password");
        MockHttpServletRequest request = new MockHttpServletRequest();
        request.addHeader("Accept-Language", "de-DE");
        RequestContextHolder.setRequestAttributes(new ServletRequestAttributes(request));
        try {
            auth.requestPasswordReset("azat@example.com");
        } finally {
            RequestContextHolder.resetRequestAttributes();
        }

        ArgumentCaptor<String> body = ArgumentCaptor.forClass(String.class);
        verify(mail).sendInBackground(eq(List.of("azat@example.com")), eq("Spielanalyse Passwort zurücksetzen"), body.capture(), anyString());
        assertThat(body.getValue()).contains("Der Link ist 30 Minuten gültig", "&amp;lang=de");
    }

    @Test
    void validTokenSetsPasswordAndClosesSessions() {
        UserAccount user = user("old-password");
        PasswordResetToken reset = new PasswordResetToken(42, AuthService.hash("raw"), NOW.plusSeconds(60), NOW);
        PasswordResetToken other = new PasswordResetToken(42, AuthService.hash("other"), NOW.plusSeconds(60), NOW);
        RefreshToken session = new RefreshToken(42, "h", NOW.plusSeconds(3600), NOW);
        when(resetTokens.findByTokenHash(AuthService.hash("raw"))).thenReturn(Optional.of(reset));
        when(resetTokens.findByUserIdAndUsedAtIsNull(42)).thenReturn(List.of(reset, other));
        when(refreshTokens.findByUserIdAndRevokedAtIsNull(42)).thenReturn(List.of(session));

        assertThat(auth.resetPassword("raw", "new-password")).isTrue();

        assertThat(hasher.verify(user.getPasswordHash(), "new-password")).isNotEqualTo(IdentityPasswordHasher.Result.FAILED);
        assertThat(reset.getUsedAt()).isEqualTo(NOW);
        assertThat(other.getUsedAt()).isEqualTo(NOW);
        assertThat(session.getRevokedAt()).isEqualTo(NOW);
    }

    @Test
    void expiredOrUsedTokenIsRejected() {
        user("old-password");
        PasswordResetToken expired = new PasswordResetToken(42, AuthService.hash("expired"), NOW.minusSeconds(1), NOW.minusSeconds(1800));
        PasswordResetToken used = new PasswordResetToken(42, AuthService.hash("used"), NOW.plusSeconds(60), NOW);
        used.setUsedAt(NOW.minusSeconds(5));
        when(resetTokens.findByTokenHash(AuthService.hash("expired"))).thenReturn(Optional.of(expired));
        when(resetTokens.findByTokenHash(AuthService.hash("used"))).thenReturn(Optional.of(used));

        assertThat(auth.resetPassword("expired", "new-password")).isFalse();
        assertThat(auth.resetPassword("used", "new-password")).isFalse();
        assertThat(auth.resetPassword("unknown", "new-password")).isFalse();
    }

    @Test
    void wrongCurrentPasswordCountsAsFailedAttempt() {
        UserAccount user = user("old-password");

        AuthService.PasswordChange result = auth.changePassword(42, "wrong", "new-password");

        assertThat(result.token()).isNull();
        assertThat(result.error()).isEqualTo("Mevcut şifre hatalı.");
        assertThat(user.getFailedLoginCount()).isEqualTo(1);
    }

    @Test
    void guestCannotChangePassword() {
        user("old-password");
        when(access.hasDirectRole(42, AccessResolver.GUEST_ROLE)).thenReturn(true);

        assertThat(auth.changePassword(42, "old-password", "new-password").error()).isEqualTo("Misafir hesabının şifresi değiştirilemez.");
    }

    @Test
    void changeIssuesNewTokensAndRevokesOtherSessions() {
        UserAccount user = user(null);
        RefreshToken session = new RefreshToken(42, "h", NOW.plusSeconds(3600), NOW);
        when(refreshTokens.findByUserIdAndRevokedAtIsNull(42)).thenReturn(List.of(session));
        when(access.roles(42)).thenReturn(List.of("User"));
        when(access.permissions(anyInt(), anyList())).thenReturn(List.of());
        when(accessTokens.issue(eq(42), eq("azat"), anyList(), anyList()))
            .thenReturn(new AccessTokenIssuer.IssuedToken("access", NOW.plusSeconds(3600)));

        // Şifresi olmayan (Google) hesap mevcut şifre olmadan şifre belirler.
        AuthService.PasswordChange result = auth.changePassword(42, null, "new-password");

        assertThat(result.error()).isNull();
        assertThat(result.token()).isNotNull();
        assertThat(hasher.verify(user.getPasswordHash(), "new-password")).isNotEqualTo(IdentityPasswordHasher.Result.FAILED);
        assertThat(session.getRevokedAt()).isEqualTo(NOW);
        verify(refreshTokens).save(any(RefreshToken.class));
    }
}