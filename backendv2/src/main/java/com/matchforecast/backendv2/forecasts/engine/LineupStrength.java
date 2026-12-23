package com.matchforecast.backendv2.forecasts.engine;

import java.util.List;
import java.util.Objects;
import java.util.Set;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.TeamLineup;

/**
 * Resmi 11'in gücü, oyuncuların sezon istatistiğinden; v1'deki LineupStrength ile aynı kural.
 * - factor: sahadaki 11'in gol + asist payı, takımın alışılmış 11'inin payıyla (oyuncunun payı × ilk 11'de başlama oranı) karşılaştırılır; fark × lineupWeight kadar gol beklentisi değişir.
 *   Resmi 11 açıklandıysa eksik oyuncu payının (AbsenceImpact.goalFactor) yerine geçer: eksik oyuncu da 11'de olmadığı için iki kez sayılmaz.
 * - keeperRested: 11'deki kaleci takımın düzenli kalecisi değilse true.
 * Ölçüm: beş ligde 4.058 takım maçı. 11'in payı alışılmıştan %10'dan fazla yüksekse takım beklenenin 1,10 katı, düşükse 0,97 katı gol attı.
 */
public final class LineupStrength {

    private static final int MIN_MATCHES = 5;
    private static final int MIN_CONTRIBUTIONS = 5;
    private static final int MIN_KNOWN_PLAYERS = 9;
    // Maçların bu kadarından azında başlayan kaleci düzenli kaleci sayılmaz.
    private static final double REGULAR_KEEPER_SHARE = 0.4;

    private LineupStrength() {
    }

    /**
     * Takımın gol beklentisinin çarpanı.
     *
     * @param lineup Takımın 11'i; yalnızca resmi 11 kullanılır, null olabilir
     * @param stats Takımın oyuncularının sezon istatistiği
     * @param weight Ağırlık (lineupWeight)
     * @return Çarpan; 11 resmi değilse ya da istatistik yetersizse null
     */
    public static Double factor(TeamLineup lineup, List<PlayerSeasonStats> stats, double weight) {
        Set<Integer> starters = starters(lineup, stats);
        int total = stats.stream().mapToInt(s -> s.goals() + s.assists()).sum();
        if (starters == null || total < MIN_CONTRIBUTIONS) {
            return null;
        }

        double matches = matches(stats);
        double usual = stats.stream().mapToDouble(s -> (s.goals() + s.assists()) * Math.min(1, s.starts() / matches)).sum();
        int today = stats.stream().filter(s -> starters.contains(s.playerId())).mapToInt(s -> s.goals() + s.assists()).sum();

        return 1 + Math.max(0, Math.min(1, weight)) * (today - usual) / total;
    }

    /**
     * @param lineup Takımın 11'i; yalnızca resmi 11 kullanılır, null olabilir
     * @param stats Takımın oyuncularının sezon istatistiği
     * @return Düzenli kaleci yerine yedeği oynuyorsa true; ölçülemiyorsa null
     */
    public static Boolean keeperRested(TeamLineup lineup, List<PlayerSeasonStats> stats) {
        if (starters(lineup, stats) == null) {
            return null;
        }

        LineupPlayer keeper = lineup.players().stream().filter(p -> "Goalkeeper".equals(p.position())).findFirst().orElse(lineup.players().get(0));
        if (keeper.playerId() == null) {
            return null;
        }

        int starts = stats.stream().filter(s -> s.playerId() == keeper.playerId()).mapToInt(PlayerSeasonStats::starts).findFirst().orElse(0);

        return starts < matches(stats) * REGULAR_KEEPER_SHARE;
    }

    private static int matches(List<PlayerSeasonStats> stats) {
        return stats.stream().mapToInt(PlayerSeasonStats::appearances).max().orElse(0);
    }

    // Resmi 11'in numarası bilinen oyuncuları; 11 resmi değilse ya da veri azsa null.
    private static Set<Integer> starters(TeamLineup lineup, List<PlayerSeasonStats> stats) {
        if (lineup == null || !TeamLineup.OFFICIAL.equals(lineup.kind()) || matches(stats) < MIN_MATCHES) {
            return null;
        }

        Set<Integer> ids = lineup.players().stream().map(LineupPlayer::playerId).filter(Objects::nonNull).collect(Collectors.toSet());

        return ids.size() >= MIN_KNOWN_PLAYERS ? ids : null;
    }
}
