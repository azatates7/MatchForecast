package com.matchforecast.backendv2.account;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.mock;

import java.time.Clock;

import com.matchforecast.backendv2.admin.AdminGuard;
import com.matchforecast.backendv2.sms.SmsSender;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.springframework.jdbc.core.simple.JdbcClient;

/**
 * Numara biçimi, maskeleme ve hash; v1'deki PhoneVerificationService ile aynı sonuçlar (v1 ile aynı users.telephone değeri).
 */
class PhoneVerificationServiceTest {

    @ParameterizedTest
    @CsvSource(delimiter = '|', value = {
        "0532 123 45 67|+905321234567",
        "5321234567|+905321234567",
        "+90 532 123 45 67|+905321234567",
        "+90 0532 123 45 67|+905321234567",
        "0090 532 123 45 67|+905321234567",
        "(0532) 123-45-67|+905321234567",
        "+44 7700 900123|+447700900123",
        "0044 7700 900123|+447700900123",
        "+1 202 555 0143|+12025550143"
    })
    void normalizesToE164(String input, String expected) {
        assertThat(PhoneVerificationService.normalize(input)).isEqualTo(expected);
    }

    @ParameterizedTest
    @CsvSource(delimiter = '|', nullValues = "NULL", value = {
        "NULL",
        "''",
        "0212 123 45 67",
        "+90 212 123 45 67",
        "532 123 45",
        "+0 1234 5678",
        "+1234567",
        "+1234567890123456"
    })
    void rejectsInvalidNumbers(String input) {
        assertThat(PhoneVerificationService.normalize(input)).isNull();
    }

    @Test
    void masksNumbers() {
        assertThat(PhoneVerificationService.hint("+905321234567")).isEqualTo("+90 5** *** ** 67");
        assertThat(PhoneVerificationService.hint("+447700900123")).isEqualTo("+447 ******* 23");
    }

    @Test
    void hashMatchesV1() {
        PhoneVerificationService service = new PhoneVerificationService(mock(JdbcClient.class), mock(AuthService.class), mock(AdminGuard.class),
            mock(SmsSender.class), Clock.systemUTC(), "0123456789abcdef0123456789abcdef", 5, 60);

        // V1: HMACSHA256(SHA256("phone:" + secret), e164), küçük harf hex.
        assertThat(service.hash("+905321234567")).isEqualTo("febd181173f3cb07ba7f5638bb5272455f6ccddf331b3e79d457882419f1be1f");
        assertThat(PhoneVerificationService.hashCode("123456")).isEqualTo("8d969eef6ecad3c29a3a629280e686cf0c3f5d5a86aff3ca12020c923adc6c92");
    }
}