package com.matchforecast.backendv2.security;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.Clock;
import java.time.Instant;
import java.time.ZoneOffset;
import java.util.List;

import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.config.SecurityConfig;
import org.junit.jupiter.api.Test;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * V2'nin ürettiği token'ın v1 ile aynı claim'leri taşıdığını ve aynı doğrulayıcıdan geçtiğini sınar.
 */
class AccessTokenIssuerTest {

    private static final JwtProperties PROPERTIES =
        new JwtProperties("test-secret-key-that-is-at-least-32-bytes!", "MatchForecast.Api", "MatchForecast.Client", 60, 7);

    private final AccessTokenIssuer issuer = new AccessTokenIssuer(PROPERTIES, Clock.systemUTC());

    @Test
    void singleRoleAndPermissionAreWrittenAsStrings() {
        AccessTokenIssuer.IssuedToken token = issuer.issue(42, "azat", List.of("User"), List.of("forecast.refresh"));
        Jwt jwt = SecurityConfig.createDecoder(PROPERTIES).decode(token.value());

        assertThat(jwt.getSubject()).isEqualTo("42");
        assertThat(jwt.getClaimAsString("unique_name")).isEqualTo("azat");
        assertThat(jwt.getClaims().get("role")).isEqualTo("User");
        assertThat(jwt.getClaims().get("perm")).isEqualTo("forecast.refresh");
        assertThat(jwt.hasClaim("mfa")).isFalse();
        assertThat(V1JwtClaims.isAdmin(jwt)).isFalse();
        assertThat(jwt.getId()).isNotBlank();
    }

    @Test
    void multipleRolesAreWrittenAsArrayAndAdminGetsTwoFactorClaim() {
        AccessTokenIssuer.IssuedToken token = issuer.issue(1, "admin", List.of("Admin", "User"), List.of("users.manage", "forecast.refresh"));
        Jwt jwt = SecurityConfig.createDecoder(PROPERTIES).decode(token.value());

        assertThat(V1JwtClaims.roles(jwt)).containsExactly("Admin", "User");
        assertThat(jwt.getClaimAsString("mfa")).isEqualTo("1");
        assertThat(V1JwtClaims.hasPermission(jwt, "anything")).isTrue();
        assertThat(V1JwtClaims.isAdmin(jwt)).isTrue();
    }

    @Test
    void expiresAfterConfiguredMinutes() {
        Clock fixed = Clock.fixed(Instant.parse("2026-12-18T18:00:00Z"), ZoneOffset.UTC);
        AccessTokenIssuer.IssuedToken token = new AccessTokenIssuer(PROPERTIES, fixed).issue(1, "u", List.of(), List.of());

        assertThat(token.expiresAt()).isEqualTo(Instant.parse("2026-12-18T19:00:00Z"));
    }
}