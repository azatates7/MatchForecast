package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.contains;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.times;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Duration;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.List;

import com.matchforecast.backendv2.mail.MailService;
import org.junit.jupiter.api.Test;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.ValueOperations;
import org.springframework.mock.env.MockEnvironment;

/**
 * Kota uyarısı: v1'deki ApiFootballQuotaTracker ile aynı eşik, aynı kilit anahtarı ve günde bir e-posta.
 */
class ApiFootballQuotaAlertTest {

    private static final OffsetDateTime NOW = OffsetDateTime.of(2026, 12, 21, 2, 30, 0, 0, ZoneOffset.ofHours(3));

    @Test
    void warningLevelFollowsV1Rules() {
        assertThat(ApiFootballQuotaAlert.warningLevel(7500, 1500, 20)).isEqualTo("low");
        assertThat(ApiFootballQuotaAlert.warningLevel(7500, 1501, 20)).isNull();
        assertThat(ApiFootballQuotaAlert.warningLevel(7500, 0, 20)).isEqualTo("empty");
        assertThat(ApiFootballQuotaAlert.warningLevel(7500, 0, 0)).isNull();
        assertThat(ApiFootballQuotaAlert.warningLevel(0, 0, 20)).isNull();
    }

    @Test
    void adminEmailsReadCommaListOrV1ArrayKeys() {
        assertThat(ApiFootballQuotaAlert.adminEmails(new MockEnvironment()
            .withProperty("matchforecast.mail.admin-emails", " a@x.com, ,b@x.com ")
            .withProperty("Smtp__AdminEmails__0", "ignored@x.com"))).containsExactly("a@x.com", "b@x.com");
        assertThat(ApiFootballQuotaAlert.adminEmails(new MockEnvironment()
            .withProperty("Smtp__AdminEmails__0", "a@x.com")
            .withProperty("Smtp__AdminEmails__1", "b@x.com"))).containsExactly("a@x.com", "b@x.com");
        assertThat(ApiFootballQuotaAlert.adminEmails(new MockEnvironment())).isEmpty();
    }

    @Test
    void sendsOncePerUtcDayAndLevelUsingSharedLock() {
        StringRedisTemplate redis = mock(StringRedisTemplate.class);
        @SuppressWarnings("unchecked")
        ValueOperations<String, String> values = mock(ValueOperations.class);
        when(redis.opsForValue()).thenReturn(values);
        when(values.setIfAbsent(anyString(), anyString(), any(Duration.class))).thenReturn(true, false);
        MailService mail = mock(MailService.class);
        ApiFootballQuotaAlert alert = alert(redis, mail, "admin@x.com");

        alert.check(7500, 1000, NOW);
        alert.check(7500, 900, NOW);

        // 02:30 İstanbul = önceki gün 23:30 UTC; v1 gibi UTC günü kullanılır. İki çağrı da kilidi dener, yalnızca ilki alır ve e-posta bir kez gider.
        verify(values, times(2)).setIfAbsent(eq("MatchForecast:apifootball:quota:warned:2026-12-20:low"), eq("1"), eq(Duration.ofHours(26)));
        verify(mail).sendTextInBackground(eq(List.of("admin@x.com")), eq("[MatchForecast][Production] API-Football günlük kotası azaldı: 1000/7500 kaldı"),
            contains("Kalan   : 1000 / 7500"), anyString());
    }

    @Test
    void noMailWithoutAdminOrAboveThreshold() {
        StringRedisTemplate redis = mock(StringRedisTemplate.class);
        MailService mail = mock(MailService.class);

        alert(redis, mail, "").check(7500, 0, NOW);
        alert(redis, mail, "admin@x.com").check(7500, 5000, NOW);

        verify(redis, never()).opsForValue();
        verify(mail, never()).sendTextInBackground(any(), anyString(), anyString(), anyString());
    }

    private static ApiFootballQuotaAlert alert(StringRedisTemplate redis, MailService mail, String admins) {
        MockEnvironment environment = new MockEnvironment()
            .withProperty("matchforecast.mail.admin-emails", admins)
            .withProperty("ASPNETCORE_ENVIRONMENT", "Production");

        return new ApiFootballQuotaAlert(redis, mail, "MatchForecast:", 20, true, environment);
    }
}