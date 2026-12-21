package com.matchforecast.backendv2.account;

import static org.assertj.core.api.Assertions.assertThat;

import java.nio.charset.StandardCharsets;
import java.time.Instant;

import org.junit.jupiter.api.Test;

/**
 * TOTP: RFC 6238 test vektörleri (SHA-1, 6 hane) ve v1'deki tekrar kullanım kuralı.
 */
class TotpTest {

    private static final byte[] SECRET = "12345678901234567890".getBytes(StandardCharsets.US_ASCII);

    @Test
    void matchesRfc6238Vectors() {
        assertThat(Totp.code(SECRET, Totp.stepAt(Instant.ofEpochSecond(59)))).isEqualTo("287082");
        assertThat(Totp.code(SECRET, Totp.stepAt(Instant.ofEpochSecond(1111111109)))).isEqualTo("081804");
        assertThat(Totp.code(SECRET, Totp.stepAt(Instant.ofEpochSecond(1234567890)))).isEqualTo("005924");
    }

    @Test
    void acceptsNeighbourStepsButNotReuse() {
        Instant now = Instant.ofEpochSecond(1111111109);
        long current = Totp.stepAt(now);

        assertThat(Totp.verify(SECRET, Totp.code(SECRET, current - 1), now, null)).isEqualTo(current - 1);
        assertThat(Totp.verify(SECRET, "081 804", now, null)).isEqualTo(current);
        assertThat(Totp.verify(SECRET, "081804", now, current)).isNull();
        assertThat(Totp.verify(SECRET, Totp.code(SECRET, current - 2), now, null)).isNull();
        assertThat(Totp.verify(SECRET, "12345", now, null)).isNull();
    }

    @Test
    void base32AndUriMatchV1() {
        assertThat(Totp.toBase32(SECRET)).isEqualTo("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ");
        assertThat(Totp.otpAuthUri("Match Forecast", "azat", SECRET)).isEqualTo(
            "otpauth://totp/Match%20Forecast:azat?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=Match%20Forecast&algorithm=SHA1&digits=6&period=30");
    }
}