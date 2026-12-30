package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Kayıtlı analiz bitmiş ya da 60. dakikayı geçmiş maçta herkese açık (v1'deki MatchDateAccessTests ile aynı kural).
 */
class SavedForecastAccessTest {

    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-21T21:00:00+03:00");
    private static final LocalDate TODAY = NOW.toLocalDate();

    private static boolean canSee(String role, String league, int dayOffset, String status, Integer elapsed) {
        MatchSummary match = new MatchSummary(9, NOW.minusHours(2).plusDays(dayOffset), league, "Turkey", "Galatasaray", "Rizespor", status, elapsed,
            null, null, null, null, 645, 611, null, null, null, null, null, 203, 2026, null);
        Jwt jwt = Jwt.withTokenValue("t").header("alg", "HS256").subject("1").claim("role", List.of(role)).claim("perm", List.of()).build();

        return MatchesController.canSeeSaved(match, jwt, GuestLeague.HOME, TODAY, NOW);
    }

    @Test
    void guestSeesOnlyOwnMatchesOnceClosed() {
        assertThat(canSee("Guest", "Süper Lig", 0, "FT", 90)).isTrue();
        assertThat(canSee("Guest", "Süper Lig", 0, "2H", 61)).isTrue();
        assertThat(canSee("Guest", "Süper Lig", 0, "2H", 60)).isFalse();
        assertThat(canSee("Guest", "Süper Lig", 0, "PST", null)).isFalse();
        assertThat(canSee("Guest", "Süper Lig", -1, "FT", 90)).isFalse();
        assertThat(canSee("Guest", "1. Lig", 0, "FT", 90)).isFalse();
    }

    @Test
    void memberSeesClosedMatchesOfAnyDay() {
        assertThat(canSee("User", "1. Lig", -30, "FT", 90)).isTrue();
        assertThat(canSee("User", "1. Lig", -30, "PST", null)).isFalse();
        assertThat(canSee("User", "1. Lig", -1, "PST", null)).isTrue();
    }
}
