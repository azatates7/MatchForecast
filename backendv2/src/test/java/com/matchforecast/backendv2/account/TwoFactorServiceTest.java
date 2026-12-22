package com.matchforecast.backendv2.account;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.Instant;
import java.util.Base64;
import java.util.List;

import com.matchforecast.backendv2.config.JwtProperties;
import com.matchforecast.backendv2.models.response.account.TwoFactorSetupResponse;
import com.matchforecast.backendv2.models.response.account.TwoFactorStatusResponse;
import com.matchforecast.backendv2.models.response.auth.TwoFactorChallengeResponse;
import com.matchforecast.backendv2.settings.AppSettingsCrypto;
import org.junit.jupiter.api.Test;
import org.springframework.mock.env.MockEnvironment;
import org.springframework.test.util.ReflectionTestUtils;

/**
 * İki adımlı doğrulama: challenge imzası ve süresi, kurulum, kod ve kurtarma kodu kuralları (v1 ile aynı).
 */
class TwoFactorServiceTest {

    private static final Instant NOW = Instant.parse("2026-12-21T10:00:00Z");
    private static final String KEY = Base64.getEncoder().encodeToString(new byte[32]);

    private final TwoFactorService service = new TwoFactorService(
        new JwtProperties("test-secret-key-that-is-long-enough-123456", "MatchForecast.Api", "MatchForecast.Client", 60, 30),
        new MockEnvironment().withProperty("AppSettings__EncryptionKey", KEY), "MatchForecast", 5);

    private static UserAccount user() {
        UserAccount user = new UserAccount();
        ReflectionTestUtils.setField(user, "id", 42);
        ReflectionTestUtils.setField(user, "userName", "azat");

        return user;
    }

    @Test
    void challengeIsSignedAndExpires() {
        TwoFactorChallengeResponse challenge = service.createChallenge(user(), NOW);

        assertThat(challenge.twoFactorRequired()).isTrue();
        assertThat(challenge.expiresAt()).isEqualTo(NOW.plusSeconds(300));
        assertThat(challenge.expiresInSeconds()).isEqualTo(300);
        assertThat(service.readChallenge(challenge.twoFactorToken(), NOW.plusSeconds(299))).isEqualTo(42);
        assertThat(service.readChallenge(challenge.twoFactorToken(), NOW.plusSeconds(301))).isNull();

        String[] parts = challenge.twoFactorToken().split("\\.");
        String forged = Base64.getUrlEncoder().withoutPadding().encodeToString("1:9999999999".getBytes()) + "." + parts[1];
        assertThat(service.readChallenge(forged, NOW)).isNull();
        assertThat(service.readChallenge("garbage", NOW)).isNull();
        assertThat(service.readChallenge(null, NOW)).isNull();
    }

    @Test
    void setupEnableAndCodes() {
        UserAccount user = user();
        TwoFactorSetupResponse setup = service.setup(user);

        assertThat(user.isTwoFactorEnabled()).isFalse();
        assertThat(setup.otpAuthUri()).startsWith("otpauth://totp/MatchForecast:azat?secret=");
        assertThat(setup.qrCodePng()).startsWith("data:image/png;base64,iVBORw0KGgo");

        byte[] secret = Base64.getDecoder().decode(new AppSettingsCrypto(KEY).decrypt(user.getTwoFactorSecret()));
        assertThat(Totp.toBase32(secret)).isEqualTo(setup.secret().replace(" ", ""));

        assertThat(service.enable(user, "000000".equals(code(secret, NOW)) ? "111111" : "000000", NOW)).isNull();
        List<String> recovery = service.enable(user, code(secret, NOW), NOW);
        assertThat(recovery).hasSize(TwoFactorService.RECOVERY_CODE_COUNT).allMatch(c -> c.matches("[A-Z2-9]{4}-[A-Z2-9]{4}"));
        assertThat(user.isTwoFactorEnabled()).isTrue();

        // Aynı kod ikinci kez kabul edilmez; sonraki adımın kodu kabul edilir.
        assertThat(service.verifyCode(user, code(secret, NOW), NOW, true)).isFalse();
        assertThat(service.verifyCode(user, code(secret, NOW.plusSeconds(30)), NOW.plusSeconds(30), true)).isTrue();

        // Kurtarma kodu tek kullanımlık; tire ve küçük harf fark etmez.
        String first = recovery.get(0).toLowerCase().replace("-", " ");
        assertThat(service.verifyCode(user, first, NOW, true)).isTrue();
        assertThat(service.verifyCode(user, first, NOW, true)).isFalse();
        assertThat(TwoFactorService.status(user).recoveryCodesLeft()).isEqualTo(7);

        TwoFactorService.disable(user);
        assertThat(TwoFactorService.status(user)).isEqualTo(new TwoFactorStatusResponse(false, 0));
        assertThat(user.getTwoFactorSecret()).isNull();
    }

    @Test
    void recoveryCodesAreNotAcceptedForSetupConfirmation() {
        UserAccount user = user();
        service.setup(user);
        user.setTwoFactorRecoveryCodes(TwoFactorService.hashRecoveryCode("ABCDEFGH"));

        assertThat(service.verifyCode(user, "ABCD-EFGH", NOW, false)).isFalse();
    }

    private static String code(byte[] secret, Instant at) {
        return Totp.code(secret, Totp.stepAt(at));
    }
}