package com.matchforecast.backendv2.forecasts.engine;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Objects;
import java.util.Set;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.ScorerChance;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.TeamLineup;

/**
 * Oyuncuların gol atma ihtimali: takımın gol beklentisi, oyunculara 90 dakikadaki golleri ve beklenen süreleriyle paylaştırılır; v1'deki ScorerChances.
 * - 90 dakikadaki gol, takım ortalamasına SHRINK_MATCHES maç kadar yaklaştırılır (az oynayan oyuncunun tek golü büyük görünmesin).
 * - Süre: resmi 11 varsa ilk 11'deki 80, yedek 20 dakika; yoksa sezon ortalaması. Kesin eksik oynamaz, şüphelinin süresi yarıya iner.
 * Ölçüm v1'deki sınıfın açıklamasında ve docs/forecast-model.md'de yazar.
 */
public final class ScorerChances {

    public static final int COUNT = 4;

    private static final int MIN_TEAM_GOALS = 5;
    private static final int MIN_KNOWN_PLAYERS = 9;
    private static final double SHRINK_MATCHES = 6;
    private static final double STARTER_MINUTES = 80;
    private static final double SUBSTITUTE_MINUTES = 20;
    private static final double UNKNOWN_LINEUP_FACTOR = 0.9;
    // Gollerin kalanı rakibin kendi kalesine attığı goldür.
    private static final double OWN_GOAL_FREE = 0.97;

    private ScorerChances() {
    }

    private record Exact(ScorerChance chance, double probability) {
    }

    private record Weighted(PlayerSeasonStats player, boolean doubtful, double weight) {
    }

    /**
     * İki takımın gol atma ihtimali en yüksek oyuncuları.
     *
     * @param home Ev sahibi
     * @param away Deplasman takımı
     * @param absences Eksik oyuncular (iki takım)
     * @return En çok 4 oyuncu, ihtimale göre azalan; veri yoksa boş
     */
    public static List<ScorerChance> top(InsightSide home, InsightSide away, List<TeamAbsence> absences) {
        return Stream.concat(of(home, absences).stream(), of(away, absences).stream())
            .sorted(Comparator.comparingDouble(Exact::probability).reversed()
                .thenComparing(Comparator.comparingInt((Exact x) -> x.chance().goals()).reversed()))
            .limit(COUNT)
            .map(Exact::chance)
            .toList();
    }

    private static List<Exact> of(InsightSide side, List<TeamAbsence> absences) {
        int goals = side.players().stream().mapToInt(PlayerSeasonStats::goals).sum();
        double played = side.players().stream().mapToInt(PlayerSeasonStats::minutes).sum() / 90.0;
        if (goals < MIN_TEAM_GOALS || played <= 0) {
            return List.of();
        }

        double average = goals / played;
        double matches = Math.max(1, side.players().stream().mapToInt(PlayerSeasonStats::appearances).max().orElse(1));
        Set<Integer> starters = starters(side.lineup());
        List<Weighted> weights = new ArrayList<>();
        for (PlayerSeasonStats player : side.players()) {
            String status = side.statusOf(player, absences);
            boolean doubtful = starters == null && TeamAbsence.DOUBTFUL.equals(status);
            double minutes;
            if (starters != null) {
                minutes = officialMinutes(player, side.lineup(), starters);
            } else if (status == null || doubtful) {
                minutes = Math.min(90, player.minutes() / matches) / (doubtful ? 2 : 1);
            } else {
                minutes = 0;
            }

            weights.add(new Weighted(player, doubtful,
                (player.goals() + SHRINK_MATCHES * average) / (player.minutes() / 90.0 + SHRINK_MATCHES) * minutes));
        }

        double total = weights.stream().mapToDouble(Weighted::weight).sum();
        if (total <= 0) {
            return List.of();
        }

        double scale = side.goals() * OWN_GOAL_FREE * (starters == null ? UNKNOWN_LINEUP_FACTOR : 1) / total;
        List<Exact> result = new ArrayList<>();
        for (Weighted x : weights) {
            if (x.weight() > 0 && x.player().goals() > 0) {
                double chance = 1 - Math.exp(-scale * x.weight());
                result.add(new Exact(new ScorerChance(side.team(), x.player().playerId(), x.player().name(), x.player().goals(), x.player().appearances(),
                    PoissonMath.toPercent(chance), x.doubtful()), chance));
            }
        }

        return result;
    }

    // Yedekler bilinmiyorsa 11'de olmayan oyuncu yedek sayılır.
    private static double officialMinutes(PlayerSeasonStats player, TeamLineup lineup, Set<Integer> starters) {
        if (starters.contains(player.playerId())) {
            return STARTER_MINUTES;
        }

        return lineup.substitutes() == null || lineup.substitutes().stream().anyMatch(s -> Objects.equals(s.playerId(), player.playerId()))
            ? SUBSTITUTE_MINUTES : 0;
    }

    /**
     * Resmi 11'in numarası bilinen oyuncuları.
     *
     * @param lineup Takımın 11'i
     * @return Oyuncu numaraları; 11 resmi değilse ya da en az 9 oyuncusu bilinmiyorsa null
     */
    public static Set<Integer> starters(TeamLineup lineup) {
        if (lineup == null || !TeamLineup.OFFICIAL.equals(lineup.kind())) {
            return null;
        }

        Set<Integer> ids = lineup.players().stream().map(LineupPlayer::playerId).filter(Objects::nonNull).collect(Collectors.toSet());

        return ids.size() >= MIN_KNOWN_PLAYERS ? ids : null;
    }
}
