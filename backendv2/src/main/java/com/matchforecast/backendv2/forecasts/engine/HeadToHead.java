package com.matchforecast.backendv2.forecasts.engine;

import java.time.Duration;
import java.util.Comparator;
import java.util.List;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * İki takımın aradaki maçları; v1'deki HeadToHead ile aynı kural.
 * - factor: aynı ligdeki son 5 karşılaşmanın averajı, maç + 2'ye bölünür ve en fazla ±2 sayılır; headToHeadWeight (0,04) ile üstel çarpan olur.
 *   Ev sahibinin beklentisi çarpılır, deplasmanınki bölünür: sürekli 2 farkla kazanan takım yaklaşık %6 kazanır.
 * - Ölçüm: beş ligde 1.935 maç; 0,04 ağırlık 1 / X / 2 sapmasını 2025-26'da 0,9951'den 0,9941'e, 2026-27'de 0,9657'den 0,9624'e indirdi.
 */
public final class HeadToHead {

    public static final int COUNT = 5;

    private static final double MAX_DIFFERENCE = 2;
    private static final Duration SAME_MATCH = Duration.ofMinutes(30);

    private HeadToHead() {
    }

    /**
     * Ev sahibinin gol beklentisinin çarpanı; deplasman takımınınki buna bölünür.
     *
     * @param meetings Aradaki maçlar, ev sahibinin gözünden
     * @param match Bu maç
     * @param weight Ağırlık (headToHeadWeight)
     * @return Çarpan; aynı ligde önceki maç yoksa 1
     */
    public static double factor(List<TeamRecentMatch> meetings, MatchSummary match, double weight) {
        List<Integer> differences = before(meetings, match).stream()
            .filter(m -> Boolean.TRUE.equals(m.isLeague()) && m.leagueId() != null && m.leagueId().equals(match.leagueId()))
            .limit(COUNT)
            .map(m -> m.goalsFor() - m.goalsAgainst())
            .toList();
        if (differences.isEmpty()) {
            return 1;
        }

        double average = differences.stream().mapToInt(Integer::intValue).sum() / (differences.size() + 2.0);

        return Math.exp(Math.max(0, Math.min(1, weight)) * Math.max(-MAX_DIFFERENCE, Math.min(MAX_DIFFERENCE, average)));
    }

    /**
     * Bu maçtan önceki, skoru bilinen karşılaşmalar, en yeni önce.
     *
     * @param meetings Aradaki maçlar
     * @param match Bu maç
     * @return Maçlar; yoksa boş
     */
    public static List<TeamRecentMatch> before(List<TeamRecentMatch> meetings, MatchSummary match) {
        return meetings.stream()
            .filter(m -> m.kickoff().isBefore(match.kickoff().minus(SAME_MATCH)) && m.goalsFor() != null && m.goalsAgainst() != null)
            .sorted(Comparator.comparing(TeamRecentMatch::kickoff).reversed())
            .toList();
    }
}
