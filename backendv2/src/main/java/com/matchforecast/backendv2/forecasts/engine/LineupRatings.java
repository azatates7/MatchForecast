package com.matchforecast.backendv2.forecasts.engine;

import java.util.List;

import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.TeamLineup;

/**
 * İlk 11 ve yedeklerdeki oyunculara sezon ortalama puanını yazar; v1'deki LineupRatings ile aynı kurallar.
 */
public final class LineupRatings {

    private LineupRatings() {
    }

    /**
     * Takımın kadrosundaki oyunculara ortalama puanlarını ekler.
     *
     * @param lineups Kadrolar (iki takım); yoksa null
     * @param team Puanı yazılacak takım
     * @param stats Takımın oyuncularının sezon istatistiği
     * @return Puanları dolu kadrolar; istatistiği ya da puanı olmayan oyuncu değişmez
     */
    public static List<TeamLineup> apply(List<TeamLineup> lineups, String team, List<PlayerSeasonStats> stats) {
        if (lineups == null || stats.isEmpty()) {
            return lineups;
        }

        return lineups.stream().map(l -> !team.equals(l.team()) ? l
            : new TeamLineup(l.team(), l.formation(), rated(l.players(), stats), l.kind(), l.coach(), rated(l.substitutes(), stats))).toList();
    }

    private static List<LineupPlayer> rated(List<LineupPlayer> players, List<PlayerSeasonStats> stats) {
        return players == null ? null : players.stream().map(p -> withRating(p, stats)).toList();
    }

    // Önce oyuncu numarası; numarası olmayan oyuncu tam adıyla eşlenir.
    private static LineupPlayer withRating(LineupPlayer player, List<PlayerSeasonStats> stats) {
        return stats.stream()
            .filter(s -> player.playerId() != null ? s.playerId() == player.playerId() : s.name() != null && s.name().equalsIgnoreCase(player.name()))
            .findFirst()
            .filter(s -> s.rating() != null)
            .map(s -> player.withRating(PoissonMath.round(s.rating(), 2)))
            .orElse(player);
    }
}
