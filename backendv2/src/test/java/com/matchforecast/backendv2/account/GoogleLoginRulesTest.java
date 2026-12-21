package com.matchforecast.backendv2.account;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.Instant;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;
import org.springframework.security.oauth2.core.OAuth2TokenValidator;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Google girişi: token kontrolleri (issuer, audience, süre), claim okuma ve kullanıcı adı türetme v1'deki kurallarla.
 */
class GoogleLoginRulesTest {

    private static final String CLIENT_ID = "client-123.apps.googleusercontent.com";

    private static Jwt jwt(String issuer, String audience, Instant expiresAt, Map<String, Object> extra) {
        Jwt.Builder builder = Jwt.withTokenValue("token").header("alg", "RS256")
            .claim("iss", issuer).audience(List.of(audience)).subject("google-sub-1")
            .issuedAt(expiresAt.minusSeconds(3600)).expiresAt(expiresAt);
        extra.forEach(builder::claim);

        return builder.build();
    }

    @Test
    void validatorChecksIssuerAudienceAndExpiry() {
        OAuth2TokenValidator<Jwt> validator = GoogleIdTokenValidator.validator(CLIENT_ID);
        Instant later = Instant.now().plusSeconds(600);

        assertThat(validator.validate(jwt("https://accounts.google.com", CLIENT_ID, later, Map.of())).hasErrors()).isFalse();
        assertThat(validator.validate(jwt("accounts.google.com", CLIENT_ID, later, Map.of())).hasErrors()).isFalse();
        assertThat(validator.validate(jwt("https://evil.example.com", CLIENT_ID, later, Map.of())).hasErrors()).isTrue();
        assertThat(validator.validate(jwt("https://accounts.google.com", "other-client", later, Map.of())).hasErrors()).isTrue();
        assertThat(validator.validate(jwt("https://accounts.google.com", CLIENT_ID, Instant.now().minusSeconds(3600), Map.of())).hasErrors()).isTrue();
    }

    @Test
    void userClaimsAreRead() {
        Instant later = Instant.now().plusSeconds(600);

        GoogleIdTokenValidator.GoogleUser user = GoogleIdTokenValidator.toUser(jwt("https://accounts.google.com", CLIENT_ID, later,
            Map.of("email", "Azat@Example.com", "email_verified", true, "name", "Azat Ateş")));
        assertThat(user).isEqualTo(new GoogleIdTokenValidator.GoogleUser("google-sub-1", "Azat@Example.com", true, "Azat Ateş"));

        assertThat(GoogleIdTokenValidator.toUser(jwt("https://accounts.google.com", CLIENT_ID, later,
            Map.of("email", "a@example.com", "email_verified", "false"))).emailVerified()).isFalse();
        assertThat(GoogleIdTokenValidator.toUser(jwt("https://accounts.google.com", CLIENT_ID, later, Map.of()))).isNull();
    }

    @Test
    void disabledWithoutClientId() {
        assertThat(new GoogleIdTokenValidator("").validate("any.token.value")).isNull();
    }

    @Test
    void userNameComesFromEmailLocalPart() {
        assertThat(GoogleLoginService.baseUserName("azat.ates+news@gmail.com")).isEqualTo("azat.atesnews");
        assertThat(GoogleLoginService.baseUserName("ab@gmail.com")).isEqualTo("user");
        assertThat(GoogleLoginService.baseUserName("çağrı.yılmaz@gmail.com")).isEqualTo("ar.ylmaz");
        assertThat(GoogleLoginService.baseUserName("x".repeat(60) + "@gmail.com")).hasSize(40);
    }
}