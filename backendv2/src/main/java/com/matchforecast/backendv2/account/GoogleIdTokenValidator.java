package com.matchforecast.backendv2.account;

import java.util.List;
import java.util.Set;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.security.oauth2.core.DelegatingOAuth2TokenValidator;
import org.springframework.security.oauth2.core.OAuth2Error;
import org.springframework.security.oauth2.core.OAuth2TokenValidator;
import org.springframework.security.oauth2.core.OAuth2TokenValidatorResult;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.security.oauth2.jwt.JwtException;
import org.springframework.security.oauth2.jwt.JwtTimestampValidator;
import org.springframework.security.oauth2.jwt.NimbusJwtDecoder;
import org.springframework.stereotype.Component;

/**
 * Google ID token'ını doğrular: imza (Google'ın yayınladığı anahtarlar), issuer, audience (bizim Client ID'miz) ve süre; v1'deki GoogleIdTokenValidator ile aynı kontroller.
 * Ek paket gerekmez: resource server'ın zaten kullandığı Nimbus çözücüsü yeterli. Anahtarlar Google'ın JWK adresinden okunur ve cache'lenir; bilinmeyen anahtar gelince kendiliğinden yenilenir.
 * Bu çözücü bean değildir: uygulamanın kendi token'larını doğrulayan JwtDecoder bean'iyle karışmasın.
 */
@Component
public class GoogleIdTokenValidator {

    static final String JWK_SET_URI = "https://www.googleapis.com/oauth2/v3/certs";
    static final Set<String> ISSUERS = Set.of("https://accounts.google.com", "accounts.google.com");

    private static final Log LOG = LogFactory.getLog(GoogleIdTokenValidator.class);

    /**
     * Doğrulanmış Google kullanıcısı.
     *
     * @param subject Google'daki kullanıcı kimliği (sub)
     * @param email E-posta
     * @param emailVerified Google e-postayı doğrulamış mı
     * @param name Görünen ad; yoksa null
     */
    public record GoogleUser(String subject, String email, boolean emailVerified, String name) {
    }

    private final String clientId;
    private volatile NimbusJwtDecoder decoder;

    /**
     * @param clientId Google OAuth Client ID (Auth__GoogleClientId); boşsa Google girişi kapalı
     */
    public GoogleIdTokenValidator(@Value("${matchforecast.auth.google-client-id:}") String clientId) {
        this.clientId = clientId == null ? "" : clientId.trim();
    }

    /**
     * @param idToken Google Identity Services butonunun verdiği ID token
     * @return Geçerliyse kullanıcı; Google girişi kapalıysa ya da token geçersizse null
     */
    public GoogleUser validate(String idToken) {
        if (clientId.isEmpty() || idToken == null || idToken.isBlank()) {
            return null;
        }

        Jwt jwt;
        try {
            jwt = decoder().decode(idToken);
        } catch (JwtException ex) {
            LOG.info("Google ID token rejected: " + ex.getMessage());

            return null;
        }

        return toUser(jwt);
    }

    /**
     * Claim'lerden kullanıcı; sub ve email zorunlu. email_verified Google'da boolean, bazı istemcilerde "true" metni olarak gelir.
     *
     * @param jwt Doğrulanmış token
     * @return Kullanıcı; zorunlu claim eksikse null
     */
    static GoogleUser toUser(Jwt jwt) {
        String subject = jwt.getSubject();
        String email = jwt.getClaimAsString("email");
        if (subject == null || subject.isBlank() || email == null || email.isBlank()) {
            return null;
        }

        Object verified = jwt.getClaims().get("email_verified");
        boolean emailVerified = verified instanceof Boolean flag ? flag : "true".equalsIgnoreCase(String.valueOf(verified));

        return new GoogleUser(subject, email, emailVerified, jwt.getClaimAsString("name"));
    }

    /**
     * @param clientId Beklenen audience
     * @return Süre + issuer (iki biçim) + audience kontrolü
     */
    static OAuth2TokenValidator<Jwt> validator(String clientId) {
        OAuth2TokenValidator<Jwt> issuerAndAudience = jwt -> {
            Object issuer = jwt.getClaims().get("iss");
            List<String> audience = jwt.getAudience();
            if (issuer == null || !ISSUERS.contains(issuer.toString())) {
                return OAuth2TokenValidatorResult.failure(new OAuth2Error("invalid_token", "Unexpected issuer.", null));
            } else if (audience == null || !audience.contains(clientId)) {
                return OAuth2TokenValidatorResult.failure(new OAuth2Error("invalid_token", "Unexpected audience.", null));
            }

            return OAuth2TokenValidatorResult.success();
        };

        return new DelegatingOAuth2TokenValidator<>(new JwtTimestampValidator(), issuerAndAudience);
    }

    private NimbusJwtDecoder decoder() {
        NimbusJwtDecoder current = decoder;
        if (current == null) {
            current = NimbusJwtDecoder.withJwkSetUri(JWK_SET_URI).build();
            current.setJwtValidator(validator(clientId));
            decoder = current;
        }

        return current;
    }
}