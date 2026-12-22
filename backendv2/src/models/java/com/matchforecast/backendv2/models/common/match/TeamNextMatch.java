package com.matchforecast.backendv2.models.common.match;

import java.time.OffsetDateTime;
import java.time.ZoneId;

/**
 * Takımın sonraki maçı, takımın gözünden (v1'deki TeamNextMatch).
 *
 * @param kickoff Başlama zamanı
 * @param competition Turnuva adı
 * @param fixtureId Maç numarası
 * @param opponent Rakip
 * @param isHome Takım ev sahibi mi
 */
public record TeamNextMatch(OffsetDateTime kickoff, String competition, int fixtureId, String opponent, Boolean isHome) {

    /**
     * @param zone Saat dilimi
     * @return Başlama zamanı verilen dilimde olan kopya
     */
    public TeamNextMatch withKickoffIn(ZoneId zone) {
        return new TeamNextMatch(kickoff.atZoneSameInstant(zone).toOffsetDateTime(), competition, fixtureId, opponent, isHome);
    }
}
