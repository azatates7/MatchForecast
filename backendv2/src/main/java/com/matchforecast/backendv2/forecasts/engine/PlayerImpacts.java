package com.matchforecast.backendv2.forecasts.engine;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Set;

import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.OutcomePercents;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.PlayerImpact;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;

/**
 * "Oynarsa / oynamazsa": her takımdan bir oyuncunun yokluğunda 1 / X / 2 olasılıkları; v1'deki PlayerImpacts.
 * - Oyuncu: oynaması şüpheli olanlardan gol ve asist payı en yüksek olan; şüpheli yoksa takımın payı en yüksek oyuncusu. Kesin eksikler ve resmi 11'de olmayanlar seçilmez.
 * - Etki, tahminde kullanılan ölçülmüş katsayıyla aynıdır: oyuncu yoksa takımın gol beklentisi payı × Forecast:AbsenceWeight kadar düşer (AbsenceImpact.goalFactor).
 */
public final class PlayerImpacts {

    private static final int MIN_CONTRIBUTIONS = 5;
    private static final double MIN_SHARE = 0.08;

    private PlayerImpacts() {
    }

    private record Pick(PlayerSeasonStats player, double share, boolean doubtful) {
    }

    /**
     * İki takımın birer oyuncusu için olasılıklar.
     *
     * @param home Ev sahibi
     * @param away Deplasman takımı
     * @param absences Eksik oyuncular (iki takım)
     * @param weight Forecast:AbsenceWeight
     * @param rho Skor tablosu düzeltmesi
     * @return Takım başına en çok bir satır; payı belirgin oyuncusu olmayan takım yer almaz
     */
    public static List<PlayerImpact> of(InsightSide home, InsightSide away, List<TeamAbsence> absences, double weight, double rho) {
        OutcomePercents with = percents(home.goals(), away.goals(), rho);
        List<PlayerImpact> result = new ArrayList<>();
        for (InsightSide side : List.of(home, away)) {
            Pick pick = candidate(side, absences);
            if (pick == null) {
                continue;
            }

            double factor = 1 - Math.max(0, Math.min(1, weight)) * pick.share();
            OutcomePercents without = side == home ? percents(home.goals() * factor, away.goals(), rho) : percents(home.goals(), away.goals() * factor, rho);
            result.add(new PlayerImpact(side.team(), pick.player().playerId(), pick.player().name(), PoissonMath.toPercent(pick.share()), pick.doubtful(),
                with, without));
        }

        return result;
    }

    private static Pick candidate(InsightSide side, List<TeamAbsence> absences) {
        int total = side.players().stream().mapToInt(p -> p.goals() + p.assists()).sum();
        if (total < MIN_CONTRIBUTIONS) {
            return null;
        }

        Set<Integer> starters = ScorerChances.starters(side.lineup());
        List<Pick> picks = new ArrayList<>();
        for (PlayerSeasonStats player : side.players()) {
            double share = (player.goals() + player.assists()) / (double) total;
            String status = side.statusOf(player, absences);
            boolean doubtful = TeamAbsence.DOUBTFUL.equals(status);
            if (share >= MIN_SHARE && (starters != null ? starters.contains(player.playerId()) : status == null || doubtful)) {
                picks.add(new Pick(player, share, starters == null && doubtful));
            }
        }

        return picks.stream()
            .min(Comparator.comparing(Pick::doubtful).reversed()
                .thenComparing(Comparator.comparingDouble(Pick::share).reversed())
                .thenComparing(Comparator.comparingInt((Pick p) -> p.player().minutes()).reversed()))
            .orElse(null);
    }

    /**
     * Gol beklentilerinden 1 / X / 2 yüzdeleri.
     *
     * @param home Ev sahibinin gol beklentisi
     * @param away Deplasman takımının gol beklentisi
     * @param rho Skor tablosu düzeltmesi
     * @return Toplamı 100 olan yüzdeler
     */
    public static OutcomePercents percents(double home, double away, double rho) {
        int[] percents = PoissonMath.toPercents(new ScoreMatrix(home, away, Math.max(-0.2, Math.min(0, rho))).outcome());

        return new OutcomePercents(percents[0], percents[1], percents[2]);
    }
}
