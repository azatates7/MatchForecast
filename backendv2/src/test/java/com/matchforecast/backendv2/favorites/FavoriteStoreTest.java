package com.matchforecast.backendv2.favorites;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.response.account.PendingFavoriteResponse;
import org.junit.jupiter.api.Test;

/**
 * Zil panelindeki bildirim durumu: v1'deki Status ve "en az biri bekliyor" filtresi.
 */
class FavoriteStoreTest {

    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-21T20:00:00+03:00");

    @Test
    void statusPrefersSentThenOff() {
        assertThat(FavoriteStore.status(true, true)).isEqualTo(FavoriteStore.SENT);
        assertThat(FavoriteStore.status(false, true)).isEqualTo(FavoriteStore.OFF);
        assertThat(FavoriteStore.status(false, false)).isEqualTo(FavoriteStore.PENDING);
    }

    @Test
    void onlyFavoritesWithAPendingNotificationAreListed() {
        List<PendingFavoriteResponse> rows = List.of(
            new PendingFavoriteResponse(1, "A", "B", KICKOFF, FavoriteStore.SENT, FavoriteStore.PENDING),
            new PendingFavoriteResponse(2, "C", "D", KICKOFF, FavoriteStore.OFF, FavoriteStore.SENT),
            new PendingFavoriteResponse(3, "E", "F", KICKOFF, FavoriteStore.PENDING, FavoriteStore.OFF));

        assertThat(FavoriteStore.pending(rows)).extracting(PendingFavoriteResponse::fixtureId).containsExactly(1, 3);
    }
}