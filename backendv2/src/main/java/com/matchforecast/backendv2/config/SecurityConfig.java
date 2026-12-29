package com.matchforecast.backendv2.config;

import java.nio.charset.StandardCharsets;
import java.time.Clock;
import java.time.Duration;
import java.util.List;

import javax.crypto.SecretKey;
import javax.crypto.spec.SecretKeySpec;

import com.matchforecast.backendv2.security.V1JwtClaims;
import com.nimbusds.jose.jwk.source.ImmutableSecret;
import com.nimbusds.jose.proc.SecurityContext;
import org.springframework.beans.factory.annotation.Value;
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
import org.springframework.security.oauth2.jwt.JwtEncoder;
import org.springframework.security.oauth2.jwt.JwtIssuerValidator;
import org.springframework.security.oauth2.jwt.JwtTimestampValidator;
import org.springframework.security.oauth2.jwt.NimbusJwtDecoder;
import org.springframework.security.oauth2.jwt.NimbusJwtEncoder;
import org.springframework.security.oauth2.server.resource.authentication.JwtAuthenticationConverter;
import org.springframework.security.oauth2.server.resource.web.BearerTokenResolver;
import org.springframework.security.oauth2.server.resource.web.DefaultBearerTokenResolver;
import org.springframework.security.web.SecurityFilterChain;

/**
 * V2 güvenlik ayarları: v1'in ürettiği JWT'yi aynı kurallarla doğrular ve aynı anahtarla token üretir.
 * Giriş, refresh ve çıkış uçları token istemez.
 */
@Configuration
public class SecurityConfig {

    /**
     * V1'deki ClockSkew ile aynı: süresi dolan token en fazla 30 sn daha kabul edilir.
     */
    static final Duration CLOCK_SKEW = Duration.ofSeconds(30);

    /**
     * Yönetim uçları; matchforecast.admin.enabled (AdminV2__Enabled) kapalıyken Admin'e de 403 döner. Yönetim v1'in panelinden yapılır.
     */
    static final String[] ADMIN_PATHS = {
        "/api/v2/admin/**", "/api/v2/users/**", "/api/v2/roles/**", "/api/v2/groups/**", "/api/v2/permissions/**",
        "/api/v2/app-settings/**", "/api/v2/ai-usage/**", "/api/v2/cache/**", "/api/v2/accuracy"
    };

    /**
     * Sağlık ve giriş uçları açık, diğer tüm uçlar geçerli token ister (v1'deki fallback policy gibi).
     *
     * @param http Spring Security yapılandırıcısı
     * @param adminEnabled Yönetim uçları açık mı
     * @return Filtre zinciri
     * @throws Exception Yapılandırma hatası
     */
    @Bean
    SecurityFilterChain securityFilterChain(HttpSecurity http, @Value("${matchforecast.admin.enabled:false}") boolean adminEnabled) throws Exception {
        JwtAuthenticationConverter authenticationConverter = new JwtAuthenticationConverter();
        authenticationConverter.setJwtGrantedAuthoritiesConverter(new V1JwtClaims());
        authenticationConverter.setPrincipalClaimName(V1JwtClaims.NAME);

        // Giriş uçlarında, paylaşım önizlemesinde ve dış bağlantılarda Authorization başlığı yok sayılır: istemci süresi dolmuş token'ı gönderse de refresh 401 almaz (v1'deki AllowAnonymous gibi).
        DefaultBearerTokenResolver defaultResolver = new DefaultBearerTokenResolver();
        BearerTokenResolver tokenResolver = request ->
            request.getRequestURI().startsWith("/api/v2/auth/") || request.getRequestURI().startsWith("/api/v2/share/")
                || request.getRequestURI().startsWith("/api/v2/links/")
                || request.getRequestURI().equals("/api/v2/accuracy/summary/showcase")
                ? null : defaultResolver.resolve(request);

        http
            .csrf(AbstractHttpConfigurer::disable) // Cookie yok, yalnızca Bearer token: CSRF riski yok.
            .sessionManagement(session -> session.sessionCreationPolicy(SessionCreationPolicy.STATELESS))
            .authorizeHttpRequests(authorize -> {
                if (!adminEnabled) {
                    authorize.requestMatchers(ADMIN_PATHS).denyAll();
                }

                authorize
                    .requestMatchers("/actuator/health", "/actuator/health/**").permitAll()
                    .requestMatchers("/api/v2/auth/token", "/api/v2/auth/refresh", "/api/v2/auth/revoke", "/api/v2/auth/forgot-password",
                        "/api/v2/auth/reset-password", "/api/v2/auth/register", "/api/v2/auth/register/verify", "/api/v2/auth/2fa",
                        "/api/v2/auth/guest", "/api/v2/auth/config", "/api/v2/auth/google", "/api/v2/auth/phone-recovery",
                        "/api/v2/auth/phone-recovery/verify").permitAll()
                    // Şifre önerisi: kayıt ekranında token yok, hiçbir veriye erişmez (PasswordController).
                    .requestMatchers("/api/v2/password").permitAll()
                    // Paylaşım önizlemesi: bağlantı önizleme botları giriş yapmaz (ShareController).
                    .requestMatchers("/api/v2/share/*").permitAll()
                    // Transfermarkt yönlendirmesi: tarayıcı yeni sekmede açar, token gönderemez (LinksController).
                    .requestMatchers("/api/v2/links/transfermarkt/*/*").permitAll()
                    // Giriş ekranı vitrini: giriş yapmamış ziyaretçiye 30 günlük isabet ve tek maçın sonucu (AccuracyController).
                    .requestMatchers("/api/v2/accuracy/summary/showcase").permitAll()
                    .anyRequest().authenticated();
            })
            .oauth2ResourceServer(resourceServer -> resourceServer
                .bearerTokenResolver(tokenResolver)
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
     * Süre hesapları tek saatten; testlerde sabit saat verilebilir.
     *
     * @return Sistem saati (UTC)
     */
    @Bean
    Clock clock() {
        return Clock.systemUTC();
    }

    /**
     * V1 ile aynı anahtarla HS256 token imzalayıcı.
     *
     * @param properties JWT ayarları
     * @return İmzalayıcı
     */
    public static JwtEncoder createEncoder(JwtProperties properties) {
        return new NimbusJwtEncoder(new ImmutableSecret<SecurityContext>(signingKey(properties)));
    }

    /**
     * HS256 imza, iss, aud ve süre kontrolü yapan doğrulayıcı; testler Spring olmadan da kullanır.
     *
     * @param properties JWT ayarları
     * @return Doğrulayıcı
     */
    public static JwtDecoder createDecoder(JwtProperties properties) {
        NimbusJwtDecoder decoder = NimbusJwtDecoder.withSecretKey(signingKey(properties)).macAlgorithm(MacAlgorithm.HS256).build();
        decoder.setJwtValidator(new DelegatingOAuth2TokenValidator<>(
            new JwtTimestampValidator(CLOCK_SKEW),
            new JwtIssuerValidator(properties.issuer()),
            new JwtClaimValidator<List<String>>(JwtClaimNames.AUD,
                audiences -> audiences != null && audiences.contains(properties.audience()))));

        return decoder;
    }

    /**
     * İmza anahtarı v1'deki gibi SecretKey'in UTF-8 byte'larıdır ve en az 32 byte olmalıdır.
     *
     * @param properties JWT ayarları
     * @return HMAC anahtarı
     */
    private static SecretKey signingKey(JwtProperties properties) {
        String secretKey = properties.secretKey();
        if (secretKey == null || secretKey.getBytes(StandardCharsets.UTF_8).length < 32) {
            throw new IllegalStateException("matchforecast.jwt.secret-key (Jwt__SecretKey) must be at least 32 bytes and equal to v1's Jwt:SecretKey.");
        }

        return new SecretKeySpec(secretKey.getBytes(StandardCharsets.UTF_8), "HmacSHA256");
    }
}