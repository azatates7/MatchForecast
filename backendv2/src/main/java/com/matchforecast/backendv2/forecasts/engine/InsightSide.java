package com.matchforecast.backendv2.forecasts.engine;

import java.util.List;

import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * Ek bilgilerin (MatchInsights) hesabında bir takımın verileri; v1'deki InsightSide.
 *
 * @param team Takımın adı
 * @param teamId API-Football takım numarası; yoksa null
 * @param goals Tahminin gol beklentisi
 * @param players Oyuncularının sezon istatistiği
 * @param lineup Resmi 11'i; açıklanmadıysa null
 * @param recent Oynanmış son maçları
 * @param next Sonraki maçları
 * @param restedRegulars Resmi 11'de dinlendirilen düzenli oyuncu sayısı; bilinmiyorsa null
 * @param probableRested Resmi 11 açıklanmadıysa muhtemel 11'de olmayan düzenli oyuncu sayısı; bilinmiyorsa null
 */
public record InsightSide(String team, Integer teamId, double goals, List<PlayerSeasonStats> players, TeamLineup lineup,
                          List<TeamRecentMatch> recent, List<TeamNextMatch> next, Integer restedRegulars, Integer probableRested) {

    /**
     * Oyuncunun eksik listesindeki durumu.
     *
     * @param player Oyuncu
     * @param absences Eksik oyuncular (iki takım)
     * @return TeamAbsence durumu; listede değilse null
     */
    public String statusOf(PlayerSeasonStats player, List<TeamAbsence> absences) {
        return absences.stream()
            .filter(a -> a.team().equals(team)
                && (a.playerId() == null ? player.name().equalsIgnoreCase(a.player()) : a.playerId() == player.playerId()))
            .map(TeamAbsence::status)
            .findFirst()
            .orElse(null);
    }
}
