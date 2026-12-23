package com.matchforecast.backendv2.models.common.match;

import java.time.OffsetDateTime;
import java.time.ZoneId;

/**
 * Takımın oynanmış bir maçı, takımın gözünden (v1'deki TeamRecentMatch).
 *
 * @param kickoff Başlama zamanı
 * @param competition Turnuva adı
 * @param result W / D / L (uzatma ve penaltıda kazanan W)
 * @param fixtureId Maç numarası
 * @param opponent Rakip
 * @param isHome Takım ev sahibi miydi
 * @param goalsFor Attığı gol
 * @param goalsAgainst Yediği gol
 * @param venueCity Statın şehri
 * @param travel Seyahat (home / bus / plane); istem aşamasında hesaplanır, burada null
 * @param isLeague Ulusal lig maçıysa true, kupa / Avrupa / milli maçsa false; tur bilinmiyorsa null
 * @param leagueId Turnuvanın API-Football numarası; bilinmiyorsa null
 * @param season Turnuvanın sezonu; bilinmiyorsa null
 * @param venueName Maçın oynandığı stat (tarafsız saha tespiti için); bilinmiyorsa null
 */
public record TeamRecentMatch(OffsetDateTime kickoff, String competition, String result, int fixtureId, String opponent, Boolean isHome,
                              Integer goalsFor, Integer goalsAgainst, String venueCity, String travel, Boolean isLeague, Integer leagueId,
                              Integer season, String venueName) {

    /**
     * Stadı bilinmeyen maç.
     */
    public TeamRecentMatch(OffsetDateTime kickoff, String competition, String result, int fixtureId, String opponent, Boolean isHome,
                           Integer goalsFor, Integer goalsAgainst, String venueCity, String travel, Boolean isLeague, Integer leagueId, Integer season) {
        this(kickoff, competition, result, fixtureId, opponent, isHome, goalsFor, goalsAgainst, venueCity, travel, isLeague, leagueId, season, null);
    }

    /**
     * Turu bilinmeyen maç.
     */
    public TeamRecentMatch(OffsetDateTime kickoff, String competition, String result, int fixtureId, String opponent, Boolean isHome,
                           Integer goalsFor, Integer goalsAgainst, String venueCity, String travel) {
        this(kickoff, competition, result, fixtureId, opponent, isHome, goalsFor, goalsAgainst, venueCity, travel, null, null, null);
    }

    /**
     * Turnuva numarası bilinmeyen maç.
     */
    public TeamRecentMatch(OffsetDateTime kickoff, String competition, String result, int fixtureId, String opponent, Boolean isHome,
                           Integer goalsFor, Integer goalsAgainst, String venueCity, String travel, Boolean isLeague) {
        this(kickoff, competition, result, fixtureId, opponent, isHome, goalsFor, goalsAgainst, venueCity, travel, isLeague, null, null);
    }

    /**
     * @param newTravel Seyahat türü
     * @return Seyahati değiştirilmiş kopya
     */
    public TeamRecentMatch withTravel(String newTravel) {
        return new TeamRecentMatch(kickoff, competition, result, fixtureId, opponent, isHome, goalsFor, goalsAgainst, venueCity, newTravel,
            isLeague, leagueId, season, venueName);
    }

    /**
     * @param zone Saat dilimi
     * @return Başlama zamanı verilen dilimde olan kopya (önbellekten okunan değer UTC'ye çevrilmiş gelir)
     */
    public TeamRecentMatch withKickoffIn(ZoneId zone) {
        return new TeamRecentMatch(kickoff.atZoneSameInstant(zone).toOffsetDateTime(), competition, result, fixtureId, opponent, isHome,
            goalsFor, goalsAgainst, venueCity, travel, isLeague, leagueId, season, venueName);
    }
}
