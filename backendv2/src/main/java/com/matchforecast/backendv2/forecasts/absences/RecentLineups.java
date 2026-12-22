package com.matchforecast.backendv2.forecasts.absences;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.forecasts.engine.AbsenceReport.TeamAbsence;
import com.matchforecast.backendv2.forecasts.engine.SquadMatcher;
import com.matchforecast.backendv2.matches.MatchData.LineupPlayer;
import com.matchforecast.backendv2.matches.MatchData.TeamLineup;

/**
 * Basında muhtemel 11'i bulunamayan takım için son maçlarının resmi 11'lerinden muhtemel 11; v1'deki RecentLineups ile aynı kurallar.
 * - Esas: en son maçın 11'i (diziliş ve sıra korunur).
 * - Kesin eksik oyuncunun yerine, önceki maçların 11'lerinde aynı mevkide en çok başlamış (eşitlikte daha yeni maçtaki) oyuncu konur; yoksa 11 oluşturulmaz.
 * - Şüpheli (Doubtful) oyuncu 11'de kalır.
 * - Muhtemel yedekler: önce son maçın kadrosundakiler, sonra son maç kadrolarında en çok yer alanlar.
 */
final class RecentLineups {

    // Süper Lig'de maç kadrosunda 12 yedek olabilir.
    static final int MAX_BENCH = 12;

    private static final int XI = 11;

    private RecentLineups() {
    }

    /**
     * @param team Takım
     * @param recent Son maçların resmi 11'leri (en yeni önce)
     * @param ruledOut Kesin eksikler
     * @return Muhtemel 11; kurulamıyorsa null
     */
    static TeamLineup build(String team, List<TeamLineup> recent, List<TeamAbsence> ruledOut) {
        if (recent.isEmpty() || recent.get(0).players().size() != XI) {
            return null;
        }

        List<LineupPlayer> players = new ArrayList<>(recent.get(0).players());
        for (int i = 0; i < players.size(); i++) {
            if (!isOut(players.get(i), ruledOut)) {
                continue;
            }

            LineupPlayer replacement = replacement(players.get(i).position(), players, recent, ruledOut);
            if (replacement == null) {
                return null;
            }

            players.set(i, replacement);
        }

        return new TeamLineup(team, recent.get(0).formation(), players, TeamLineup.PROBABLE, null);
    }

    /**
     * @param lineup Muhtemel 11
     * @param recent Son maçların resmi kadroları (en yeni önce)
     * @param ruledOut Kesin eksikler
     * @return Muhtemel yedekler; son maçlarda yedek bilgisi yoksa boş
     */
    static List<LineupPlayer> bench(TeamLineup lineup, List<TeamLineup> recent, List<TeamAbsence> ruledOut) {
        int size = Math.min(MAX_BENCH, recent.stream().mapToInt(l -> l.substitutes() == null ? 0 : l.substitutes().size()).max().orElse(0));
        if (size == 0) {
            return List.of();
        }

        Map<Object, Appearances> squad = new LinkedHashMap<>();
        for (int order = 0; order < recent.size(); order++) {
            List<LineupPlayer> players = new ArrayList<>(recent.get(order).players());
            if (recent.get(order).substitutes() != null) {
                players.addAll(recent.get(order).substitutes());
            }

            for (LineupPlayer player : players) {
                if (!inLineup(player, lineup) && !isOut(player, ruledOut)) {
                    int latest = order;
                    squad.merge(key(player), new Appearances(player, latest, 1), (seen, added) -> new Appearances(seen.player(), seen.latest(), seen.count() + 1));
                }
            }
        }

        // En son maçın kadrosundakiler önce; eski maçlarda sık görünen ama son maçta kadroda olmayanlar sonra.
        return squad.values().stream()
            .sorted(Comparator.comparingInt((Appearances a) -> a.latest() == 0 ? 0 : 1)
                .thenComparing(Comparator.comparingInt(Appearances::count).reversed())
                .thenComparingInt(Appearances::latest))
            .limit(size)
            .map(Appearances::player)
            .toList();
    }

    /**
     * @param lineup Kadro
     * @param absences Eksikler
     * @return Muhtemel 11'de bu maçta kesin oynamayacak bir oyuncu varsa true; resmi 11'e bakılmaz
     */
    static boolean includesRuledOut(TeamLineup lineup, List<TeamAbsence> absences) {
        List<TeamAbsence> ruledOut = ruledOut(lineup.team(), absences);

        return TeamLineup.PROBABLE.equals(lineup.kind()) && lineup.players().stream().anyMatch(player -> isOut(player, ruledOut));
    }

    /**
     * @param team Takım
     * @param absences Eksikler
     * @return Takımın kesin eksikleri (şüpheliler hariç)
     */
    static List<TeamAbsence> ruledOut(String team, List<TeamAbsence> absences) {
        return absences.stream().filter(a -> team.equals(a.team()) && !TeamAbsence.DOUBTFUL.equals(a.status())).toList();
    }

    private static LineupPlayer replacement(String position, List<LineupPlayer> players, List<TeamLineup> recent, List<TeamAbsence> ruledOut) {
        if (position == null) {
            return null;
        }

        Map<Object, Appearances> starters = new LinkedHashMap<>();
        for (int order = 1; order < recent.size(); order++) {
            for (LineupPlayer player : recent.get(order).players()) {
                if (position.equals(player.position()) && !isOut(player, ruledOut) && players.stream().noneMatch(p -> key(p).equals(key(player)))) {
                    starters.merge(key(player), new Appearances(player, order, 1), (seen, added) -> new Appearances(seen.player(), seen.latest(), seen.count() + 1));
                }
            }
        }

        // Sıralama kararlıdır: eşitlikte daha yeni maçta görülen önce gelir.
        return starters.values().stream().sorted(Comparator.comparingInt(Appearances::count).reversed()).map(Appearances::player).findFirst().orElse(null);
    }

    private static boolean inLineup(LineupPlayer player, TeamLineup lineup) {
        return lineup.players().stream().anyMatch(p -> p.playerId() != null && player.playerId() != null
            ? p.playerId().equals(player.playerId())
            : SquadMatcher.sameName(p.name(), player.name()));
    }

    private static boolean isOut(LineupPlayer player, List<TeamAbsence> ruledOut) {
        return ruledOut.stream().anyMatch(a -> a.playerId() != null && player.playerId() != null
            ? a.playerId().equals(player.playerId())
            : SquadMatcher.sameName(a.player(), player.name()));
    }

    private static Object key(LineupPlayer player) {
        return player.playerId() == null ? player.name() : player.playerId();
    }

    /**
     * @param player Oyuncu (en yeni maçtaki kaydı)
     * @param latest En son yer aldığı maçın sırası (0 = son maç)
     * @param count Yer aldığı maç sayısı
     */
    private record Appearances(LineupPlayer player, int latest, int count) {
    }
}
