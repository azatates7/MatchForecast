package com.matchforecast.backendv2.config;

import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.List;

import javax.crypto.SecretKey;
import javax.crypto.spec.SecretKeySpec;

import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.security.config.annotation.web.builders.HttpSecurity;
import org.springframework.security.config.annotation.web.configurers.AbstractHttpConfigurer;
import org.springframework.security.config.http.SessionCreationPolicy;
import org.springframework.security.oauth2.core.DelegatingOAuth2TokenValidator;
import org.springframework.security.oauth2.jose.jws.MacAlgorithm;
import org.springframework.security.oauth2.jwt.JwtClaimNames;
import org.springframework.security.oauth2.jwt.JwtClaimValidator;
import org.springframework.security.oauth2.jwt.JwtDecoder;
import org.springframework.security.oauth2.jwt.JwtIssuerValidator;
import org.springframework.security.oauth2.jwt.JwtTimestampValidator;
import org.springframework.security.oauth2.jwt.NimbusJwtDecoder;
import org.springframework.security.oauth2.server.resource.authentication.JwtAuthenticationConverter;
import org.springframework.security.web.SecurityFilterChain;

/**
 * V2 güvenlik ayarları: v1'in ürettiği JWT'yi aynı kurallarla doğrular.
 * Token üretimi (giriş, refresh) şimdilik yalnızca v1'dedir.
 */
@Configuration
public class SecurityConfig {

    /**
     * V1'deki ClockSkew ile aynı: süresi dolan token en fazla 30 sn daha kabul edilir.
     */
    static final Duration CLOCK_SKEW = Duration.ofSeconds(30);

    /**
     * Sağlık uçları açık, diğer tüm uçlar geçerli token ister (v1'deki fallback policy gibi).
     *
     * @param http Spring Security yapılandırıcısı
     * @return Filtre zinciri
     * @throws Exception Yapılandırma hatası
     */
    @Bean
    SecurityFilterChain securityFilterChain(HttpSecurity http) throws Exception {
        JwtAuthenticationConverter authenticationConverter = new JwtAuthenticationConverter();
        authenticationConverter.setJwtGrantedAuthoritiesConverter(new V1JwtClaims());
        authenticationConverter.setPrincipalClaimName(V1JwtClaims.NAME);

        http
            .csrf(AbstractHttpConfigurer::disable) // Cookie yok, yalnızca Bearer token: CSRF riski yok.
            .sessionManagement(session -> session.sessionCreationPolicy(SessionCreationPolicy.STATELESS))
            .authorizeHttpRequests(authorize -> authorize
                .requestMatchers("/actuator/health", "/actuator/health/**").permitAll()
                .anyRequest().authenticated())
            .oauth2ResourceServer(resourceServer -> resourceServer
                .jwt(jwt -> jwt.jwtAuthenticationConverter(authenticationConverter)));

        return http.build();
    }

    /**
     * Ayarlardan JWT doğrulayıcı.
     *
     * @param properties JWT ayarları
     * @return Doğrulayıcı
     */
    @Bean
    JwtDecoder jwtDecoder(JwtProperties properties) {
        return createDecoder(properties);
    }

    /**
     * HS256 imza, iss, aud ve süre kontrolü yapan doğrulayıcı; testler Spring olmadan da kullanır.
     * Anahtar v1'deki gibi SecretKey'in UTF-8 byte'larıdır ve en az 32 byte olmalıdır.
     *
     * @param properties JWT ayarları
     * @return Doğrulayıcı
     */
    public static JwtDecoder createDecoder(JwtProperties properties) {
        String secretKey = properties.secretKey();
        if (secretKey == null || secretKey.getBytes(StandardCharsets.UTF_8).length < 32) {
            throw new IllegalStateException("matchforecast.jwt.secret-key (Jwt__SecretKey) must be at least 32 bytes and equal to v1's Jwt:SecretKey.");
        }

        SecretKey key = new SecretKeySpec(secretKey.getBytes(StandardCharsets.UTF_8), "HmacSHA256");
        NimbusJwtDecoder decoder = NimbusJwtDecoder.withSecretKey(key).macAlgorithm(MacAlgorithm.HS256).build();
        decoder.setJwtValidator(new DelegatingOAuth2TokenValidator<>(
            new JwtTimestampValidator(CLOCK_SKEW),
            new JwtIssuerValidator(properties.issuer()),
            new JwtClaimValidator<List<String>>(JwtClaimNames.AUD,
                audiences -> audiences != null && audiences.contains(properties.audience()))));

        return decoder;
    }
}