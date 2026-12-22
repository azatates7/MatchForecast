package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;

import com.matchforecast.backendv2.models.request.auth.RegisterRequest;
import org.junit.jupiter.api.Test;

/**
 * Kayıt formunun kuralları; v1'deki RegisterRequest doğrulamasıyla aynı.
 */
class RegisterRequestRulesTest {

    @Test
    void validRequestPasses() {
        assertThat(AuthController.registerError(new RegisterRequest("Azat.Ates_7", "azat@example.com", "12345678", null))).isNull();
    }

    @Test
    void invalidFieldsAreRejected() {
        assertThat(AuthController.registerError(new RegisterRequest("az", "azat@example.com", "12345678", null))).startsWith("Kullanıcı adı");
        assertThat(AuthController.registerError(new RegisterRequest("azat ates", "azat@example.com", "12345678", null))).startsWith("Kullanıcı adı");
        assertThat(AuthController.registerError(new RegisterRequest("azat", "azat@@example.com", "12345678", null))).startsWith("Geçerli bir e-posta");
        assertThat(AuthController.registerError(new RegisterRequest("azat", "azat@example.com", "1234567", null))).startsWith("Şifre");
        assertThat(AuthController.registerError(new RegisterRequest("azat", "azat@example.com", "12345678", "x".repeat(101))))
            .startsWith("Görünen ad");
    }
}