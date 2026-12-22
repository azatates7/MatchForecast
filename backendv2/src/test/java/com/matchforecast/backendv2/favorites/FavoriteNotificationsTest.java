package com.matchforecast.backendv2.favorites;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.push.PushSender.PushMessage;
import org.junit.jupiter.api.Test;

/**
 * Favori maç bildirimlerinin metinleri.
 */
class FavoriteNotificationsTest {

    private static final MatchSummary MATCH = new MatchSummary(7, OffsetDateTime.parse("2026-12-22T17:00:00Z"), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "NS", null, null, null, null, null, null, null, null, null, null, null, null, 203, 2026, null);

    @Test
    void messagesUseTheUsersLanguageAndIstanbulTime() {
        assertThat(FavoriteNotifications.lineupsMessage(MATCH, "tr")).isEqualTo(new PushMessage("Kadrolar açıklandı",
            "Galatasaray – Fenerbahçe: ilk 11'ler belli oldu. Başlama 20:00.", "/#match/7", "match-7-lineups"));
        assertThat(FavoriteNotifications.lineupsMessage(MATCH, "en").body())
            .isEqualTo("Galatasaray – Fenerbahçe: starting XIs are out. Kick-off 20:00.");
        assertThat(FavoriteNotifications.kickoffMessage(MATCH, null)).isEqualTo(new PushMessage("Maç başladı",
            "Galatasaray – Fenerbahçe maçı başladı.", "/#match/7", "match-7-kickoff"));
        assertThat(FavoriteNotifications.kickoffMessage(MATCH, "en-US").title()).isEqualTo("Kick-off");
    }
}
