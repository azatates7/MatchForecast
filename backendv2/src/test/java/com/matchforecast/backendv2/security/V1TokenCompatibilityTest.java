package com.matchforecast.backendv2.security;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import java.nio.charset.StandardCharsets;
import java.time.Instant;
import java.util.Date;
import java.util.List;
import java.util.UUID;

import com.nimbusds.jose.JWSAlgorithm;
import com.nimbusds.jose.JWSHeader;
import com.nimbusds.jose.crypto.MACSigner;
import com.nimbusds.jwt.JWTClaimsSet;
import com.nimbusds.jwt.SignedJWT;
import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.config.SecurityConfig;
import org.junit.jupiter.api.Test;
import org.springframework.security.core.GrantedAuthority;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.security.oauth2.jwt.JwtDecoder;
import org.springframework.security.oauth2.jwt.JwtException;
import org.springframework.security.oauth2.jwt.JwtValidationException;

/**
 * V1'in (.NET JwtTokenService) ürettiği biçimdeki token'ların v2'de doğru doğrulandığını ve okunduğunu sınar.
 * Token'lar v1 ile aynı claim adları ve HS256 imzayla elle üretilir; DB / Redis gerekmez.
 */
class V1TokenCompatibilityTest {

    private static final String SECRET = "test-secret-key-that-is-at-least-32-bytes!";
    private static final JwtProperties PROPERTIES = new JwtProperties(SECRET, "MatchForecast.Api", "MatchForecast.Client", 60, 7);
    private final JwtDecoder decoder = SecurityConfig.createDecoder(PROPERTIES);

    @Test
    void singleRoleAsStringIsRead() throws Exception {
        Jwt jwt = decoder.decode(token(claims().claim("role", "User").claim("perm", "forecast.refresh"), SECRET));

        assertThat(jwt.getSubject()).isEqualTo("42");
        assertThat(V1JwtClaims.roles(jwt)).containsExactly("User");
        assertThat(authorities(jwt)).containsExactlyInAnyOrder("ROLE_User", "PERM_forecast.refresh");
        assertThat(V1JwtClaims.hasPermission(jwt, "forecast.refresh")).isTrue();
        assertThat(V1JwtClaims.hasPermission(jwt, "users.manage")).isFalse();
    }

    @Test
    void multipleRolesAsArrayAreRead() throws Exception {
        Jwt jwt = decoder.decode(token(claims().claim("role", List.of("User", "Editor")), SECRET));

        assertThat(V1JwtClaims.roles(jwt)).containsExactly("User", "Editor");
        assertThat(V1JwtClaims.permissions(jwt)).isEmpty();
    }

    @Test
    void adminHasEveryPermissionOnlyWithTwoFactorClaim() throws Exception {
        Jwt withTwoFactor = decoder.decode(token(claims().claim("role", "Admin").claim("mfa", "1"), SECRET));
        Jwt withoutTwoFactor = decoder.decode(token(claims().claim("role", "Admin"), SECRET));

        assertThat(V1JwtClaims.hasPermission(withTwoFactor, "users.manage")).isTrue();
        assertThat(V1JwtClaims.hasPermission(withoutTwoFactor, "users.manage")).isFalse();
    }

    @Test
    void wrongSecretIsRejected() throws Exception {
        String token = token(claims(), "another-secret-key-that-is-at-least-32-bytes");

        assertThatThrownBy(() -> decoder.decode(token)).isInstanceOf(JwtException.class);
    }

    @Test
    void wrongAudienceIsRejected() throws Exception {
        String token = token(claims().audience("SomeOther.Client"), SECRET);

        assertThatThrownBy(() -> decoder.decode(token)).isInstanceOf(JwtValidationException.class);
    }

    @Test
    void expiredTokenIsRejectedAfterClockSkew() throws Exception {
        // Gerçekçi süresi dolmuş token: bir saat önce üretilmiş, 60 sn önce bitmiş (30 sn toleransın dışında).
        // Iat şimdi kalıp exp geçmişte olursa Spring token'ı doğrulamaya gelmeden "exp, iat'ten önce" diye reddeder; test asıl kuralı sınamaz.
        Instant now = Instant.now();
        String token = token(claims()
            .issueTime(Date.from(now.minusSeconds(3600)))
            .notBeforeTime(Date.from(now.minusSeconds(3600)))
            .expirationTime(Date.from(now.minusSeconds(60))), SECRET);

        assertThatThrownBy(() -> decoder.decode(token)).isInstanceOf(JwtValidationException.class);
    }

    @Test
    void shortSecretFailsAtStartup() {
        JwtProperties shortKey = new JwtProperties("too-short", "MatchForecast.Api", "MatchForecast.Client", 60, 7);

        assertThatThrownBy(() -> SecurityConfig.createDecoder(shortKey)).isInstanceOf(IllegalStateException.class);
    }

    /**
     * V1'in JwtTokenService.CreateAccessToken çıktısıyla aynı temel claim'ler.
     *
     * @return Değiştirilebilir claim oluşturucu
     */
    private static JWTClaimsSet.Builder claims() {
        Instant now = Instant.now();

        return new JWTClaimsSet.Builder()
            .subject("42")
            .claim("unique_name", "azat")
            .jwtID(UUID.randomUUID().toString())
            .issuer("MatchForecast.Api")
            .audience("MatchForecast.Client")
            .issueTime(Date.from(now))
            .notBeforeTime(Date.from(now))
            .expirationTime(Date.from(now.plusSeconds(3600)));
    }

    /**
     * Claim'leri HS256 ile imzalar.
     *
     * @param claims Claim oluşturucu
     * @param secret İmza anahtarı
     * @return Kompakt JWT
     * @throws Exception İmza hatası
     */
    private static String token(JWTClaimsSet.Builder claims, String secret) throws Exception {
        SignedJWT jwt = new SignedJWT(new JWSHeader(JWSAlgorithm.HS256), claims.build());
        jwt.sign(new MACSigner(secret.getBytes(StandardCharsets.UTF_8)));

        return jwt.serialize();
    }

    /**
     * Token'dan üretilen authority adları.
     *
     * @param jwt Doğrulanmış token
     * @return Authority adları
     */
    private static List<String> authorities(Jwt jwt) {
        return new V1JwtClaims().convert(jwt).stream().map(GrantedAuthority::getAuthority).toList();
    }
}