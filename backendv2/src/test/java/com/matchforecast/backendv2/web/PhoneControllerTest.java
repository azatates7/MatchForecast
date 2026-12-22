package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.util.List;

import com.matchforecast.backendv2.account.PhoneVerificationService;
import com.matchforecast.backendv2.models.request.account.PhoneRequest;
import com.matchforecast.backendv2.models.request.auth.PhoneRecoveryRequest;
import com.matchforecast.backendv2.models.request.auth.PhoneRecoveryVerifyRequest;
import com.matchforecast.backendv2.models.response.account.PhoneCodeSentResponse;
import com.matchforecast.backendv2.models.response.auth.PhoneRecoveryResponse;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Kurtarma telefonu ve SMS ile şifre kurtarma uçlarının kuralları (v1'deki PhoneController ve AuthController phone-recovery).
 */
class PhoneControllerTest {

    private final PhoneVerificationService phones = mock(PhoneVerificationService.class);
    private final PhoneController controller = new PhoneController(phones);

    private static Jwt jwt(String role) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject("7").claim("role", List.of(role)).build();
    }

    @Test
    void onlyAdminRoleCanUsePhone() {
        assertThat(controller.get(jwt("User")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        assertThat(controller.start(jwt("User"), new PhoneRequest("05321234567")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        verify(phones, never()).startChange(anyInt(), anyString());
    }

    @Test
    void inactiveAdminIsForbidden() {
        when(phones.isActiveUser(7)).thenReturn(false);

        assertThat(controller.get(jwt("Admin")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
    }

    @Test
    void startMapsServiceResult() {
        when(phones.isActiveUser(7)).thenReturn(true);
        when(phones.startChange(7, "05321234567"))
            .thenReturn(new PhoneVerificationService.StartResult(new PhoneCodeSentResponse("+90 5** *** ** 67", null, 6), null, HttpStatus.ACCEPTED));
        when(phones.startChange(7, "123")).thenReturn(new PhoneVerificationService.StartResult(null, "Geçersiz", HttpStatus.BAD_REQUEST));

        assertThat(controller.start(jwt("Admin"), new PhoneRequest("05321234567")).getStatusCode()).isEqualTo(HttpStatus.ACCEPTED);
        assertThat(controller.start(jwt("Admin"), new PhoneRequest("123")).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(controller.start(jwt("Admin"), new PhoneRequest(" ")).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(controller.start(jwt("Admin"), new PhoneRequest("1".repeat(33))).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
    }

    @Test
    void phoneRecoveryValidatesAndMaps() {
        AuthController auth = new AuthController(null, null, null, "", null, null, phones);
        when(phones.startRecovery("a@b.com", "05321234567")).thenReturn(new PhoneCodeSentResponse("+90 5** *** ** 67", null, 6));
        when(phones.verifyRecovery("a@b.com", "123456")).thenReturn(new PhoneVerificationService.RecoveryResult("token", null));
        when(phones.verifyRecovery("a@b.com", "000000")).thenReturn(new PhoneVerificationService.RecoveryResult(null, "Kod hatalı."));

        assertThat(auth.phoneRecovery(new PhoneRecoveryRequest("a@b.com", "05321234567")).getStatusCode()).isEqualTo(HttpStatus.ACCEPTED);
        // Numara geçersizse servis null döner => 400.
        assertThat(auth.phoneRecovery(new PhoneRecoveryRequest("a@b.com", "12")).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(auth.phoneRecovery(new PhoneRecoveryRequest("ab.com", "05321234567")).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(auth.phoneRecoveryVerify(new PhoneRecoveryVerifyRequest("a@b.com", "123456")).getBody())
            .isEqualTo(new PhoneRecoveryResponse("token"));
        assertThat(auth.phoneRecoveryVerify(new PhoneRecoveryVerifyRequest("a@b.com", "000000")).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(auth.phoneRecoveryVerify(new PhoneRecoveryVerifyRequest("a@b.com", null)).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
    }
}