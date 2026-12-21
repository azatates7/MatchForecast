package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.util.List;

import org.junit.jupiter.api.Test;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Seçilebilen tarihler: yetkisiz kullanıcı dün, bugün ve yarın; geçmiş gün yalnızca kayıtlı analizlerden (v1'deki MatchDateAccess).
 */
class MatchDateAccessTest {

    private static final LocalDate TODAY = LocalDate.of(2026, 12, 21);

    private static Jwt jwt(List<String> roles, List<String> permissions) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject("1").claim("role", roles).claim("perm", permissions).build();
    }

    @Test
    void userSeesYesterdayTodayAndTomorrow() {
        Jwt user = jwt(List.of("User"), List.of());

        assertThat(MatchAccess.isDateAllowed(user, TODAY.minusDays(1), TODAY)).isTrue();
        assertThat(MatchAccess.isDateAllowed(user, TODAY.plusDays(1), TODAY)).isTrue();
        assertThat(MatchAccess.isDateAllowed(user, TODAY.minusDays(2), TODAY)).isFalse();
        assertThat(MatchAccess.isDateAllowed(user, TODAY.plusDays(2), TODAY)).isFalse();
        assertThat(MatchAccess.isDateAllowed(jwt(List.of("User"), List.of("matches.any-date")), TODAY.minusDays(30), TODAY)).isTrue();
        assertThat(MatchAccess.onlyAnalyzed(TODAY.minusDays(1), TODAY)).isTrue();
        assertThat(MatchAccess.onlyAnalyzed(TODAY, TODAY)).isFalse();
    }
}