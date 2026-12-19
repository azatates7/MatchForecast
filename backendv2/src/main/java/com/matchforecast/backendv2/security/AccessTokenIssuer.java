package com.matchforecast.backendv2.security;

import java.time.Clock;
import java.time.Instant;
import java.time.temporal.ChronoUnit;
import java.util.List;
import java.util.UUID;

import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.config.SecurityConfig;
import org.springframework.security.oauth2.jose.jws.MacAlgorithm;
import org.springframework.security.oauth2.jwt.JwsHeader;
import org.springframework.security.oauth2.jwt.JwtClaimsSet;
import org.springframework.security.oauth2.jwt.JwtEncoder;
import org.springframework.security.oauth2.jwt.JwtEncoderParameters;
import org.springframework.stereotype.Component;

/**
 * V1'deki JwtTokenService.CreateAccessToken ile aynı içerikte HS256 access token üretir.
 * Claim'ler: sub, unique_name, jti, role, perm, mfa (yalnızca Admin), iss, aud, iat, nbf, exp.
 * .NET gibi tek değerli claim string, çok değerli claim dizi olarak yazılır.
 */
@Component
public class AccessTokenIssuer {

    private final JwtEncoder encoder;
    private final JwtProperties properties;
    private final Clock clock;

    /**
     * @param properties JWT ayarları
     * @param clock Saat
     */
    public AccessTokenIssuer(JwtProperties properties, Clock clock) {
        this.encoder = SecurityConfig.createEncoder(properties);
        this.properties = properties;
        this.clock = clock;
    }

    /**
     * Access token üretir.
     *
     * @param userId Kullanıcı id
     * @param userName Kullanıcı adı
     * @param roles Etkin roller (Admin 2FA kuralı uygulanmış)
     * @param permissions Etkin yetkiler
     * @return Token ve son geçerlilik anı
     */
    public IssuedToken issue(int userId, String userName, List<String> roles, List<String> permissions) {
        Instant now = clock.instant().truncatedTo(ChronoUnit.SECONDS);
        Instant expiresAt = now.plus(properties.expiryMinutes(), ChronoUnit.MINUTES);

        JwtClaimsSet.Builder claims = JwtClaimsSet.builder()
            .subject(String.valueOf(userId))
            .claim(V1JwtClaims.NAME, userName)
            .id(UUID.randomUUID().toString())
            .issuer(properties.issuer())
            .audience(List.of(properties.audience()))
            .issuedAt(now)
            .notBefore(now)
            .expiresAt(expiresAt);

        if (!roles.isEmpty()) {
            claims.claim(V1JwtClaims.ROLE, singleOrList(roles));
        }

        if (roles.contains(V1JwtClaims.ADMIN_ROLE)) {
            claims.claim(V1JwtClaims.TWO_FACTOR, "1");
        }

        if (!permissions.isEmpty()) {
            claims.claim(V1JwtClaims.PERMISSION, singleOrList(permissions));
        }

        JwsHeader header = JwsHeader.with(MacAlgorithm.HS256).build();
        String token = encoder.encode(JwtEncoderParameters.from(header, claims.build())).getTokenValue();

        return new IssuedToken(token, expiresAt);
    }

    /**
     * .NET'teki gibi: tek değer string, birden fazla değer dizi.
     *
     * @param values Değerler
     * @return String veya liste
     */
    private static Object singleOrList(List<String> values) {
        return values.size() == 1 ? values.get(0) : List.copyOf(values);
    }

    /**
     * Üretilen token.
     *
     * @param value Kompakt JWT
     * @param expiresAt Son geçerlilik anı
     */
    public record IssuedToken(String value, Instant expiresAt) {
    }
}