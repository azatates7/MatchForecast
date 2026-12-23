package com.matchforecast.backendv2.forecasts.engine;

import java.util.List;

import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;

/**
 * Eksik oyuncunun takımdaki ağırlığı, sezon istatistiğinden; v1'deki AbsenceImpact ile aynı kurallar.
 * - ContributionShare: takımın gol + asistlerindeki payı. MinutesShare: en çok oynayan oyuncunun süresine göre payı.
 * - GoalFactor: kesin eksiklerin toplam payı × absenceWeight kadar takımın gol beklentisi düşer. Uzun süredir sakat oyuncunun payı zaten küçüktür, çift sayılmaz.
 * - opponentFactor: düzenli kaleci ve savunma oyuncusu eksikse rakibin gol beklentisi hafifçe artar. Ölçümde etki küçük ve belirsiz çıktı, katsayılar bu yüzden düşüktür.
 */
public final class AbsenceImpact {

    // Az golde tek bir gol büyük pay görünür; pay hesaplanmaz.
    private static final int MIN_CONTRIBUTIONS = 5;

    // Süre payı bundan düşük kaleci yedektir, yokluğu sayılmaz.
    private static final double REGULAR_KEEPER_MINUTES = 0.6;
    // Sahadaki savunma oyuncusu sayısı: süre payları toplamı buna bölününce savunmanın eksik kısmı çıkar.
    private static final double DEFENDERS = 4;

    private AbsenceImpact() {
    }

    /**
     * Eksik oyunculara gol ve süre payını yazar.
     *
     * @param players Eksik oyuncular (iki takım)
     * @param team Payı yazılacak takım
     * @param stats Takımın oyuncularının sezon istatistiği
     * @return Payları dolu liste; istatistiği bulunamayan oyuncu değişmez
     */
    public static List<TeamAbsence> withShares(List<TeamAbsence> players, String team, List<PlayerSeasonStats> stats) {
        if (stats.isEmpty()) {
            return players;
        }

        int contributions = stats.stream().mapToInt(s -> s.goals() + s.assists()).sum();
        int minutes = stats.stream().mapToInt(PlayerSeasonStats::minutes).max().orElse(0);

        return players.stream().map(player -> {
            PlayerSeasonStats own = team.equals(player.team()) ? find(player, stats) : null;
            if (own == null) {
                return player;
            }

            return player.withShares(
                contributions >= MIN_CONTRIBUTIONS ? Double.valueOf(PoissonMath.round((own.goals() + own.assists()) / (double) contributions, 2)) : null,
                minutes > 0 ? Double.valueOf(PoissonMath.round(own.minutes() / (double) minutes, 2)) : null);
        }).toList();
    }

    /**
     * Takımın gol beklentisinin çarpanı; şüpheli oyuncular sayılmaz.
     *
     * @param players Eksik oyuncular (iki takım)
     * @param team Takım
     * @param weight Kesin eksiklerin payının ne kadarının düşüleceği (absenceWeight)
     * @return 0 ile 1 arasında çarpan; eksik yoksa 1
     */
    public static double goalFactor(List<TeamAbsence> players, String team, double weight) {
        double share = players.stream()
            .filter(player -> team.equals(player.team()) && !TeamAbsence.DOUBTFUL.equals(player.status()) && player.contributionShare() != null)
            .mapToDouble(TeamAbsence::contributionShare)
            .sum();

        return 1 - Math.max(0, Math.min(1, weight)) * Math.min(1, share);
    }

    /**
     * Takımın kaleci ve savunma eksikleri yüzünden rakibinin gol beklentisinin çarpanı; şüpheli oyuncular sayılmaz.
     *
     * @param players Eksik oyuncular (iki takım)
     * @param team Eksikleri sayılan takım
     * @param keeperWeight Kaleci katsayısı (keeperAbsenceWeight)
     * @param defenceWeight Savunma katsayısı (defenceAbsenceWeight)
     * @param keeperRested Resmi 11'de yedek kaleci varsa true (LineupStrength.keeperRested); bilinmiyorsa null, eksik listesine bakılır
     * @return 1 ya da biraz üstü
     */
    public static double opponentFactor(List<TeamAbsence> players, String team, double keeperWeight, double defenceWeight, Boolean keeperRested) {
        List<TeamAbsence> certain = players.stream().filter(p -> team.equals(p.team()) && !TeamAbsence.DOUBTFUL.equals(p.status())).toList();
        boolean keeper = keeperRested != null ? keeperRested : certain.stream()
            .anyMatch(p -> "Goalkeeper".equals(p.position()) && p.minutesShare() != null && p.minutesShare() >= REGULAR_KEEPER_MINUTES);
        double defence = Math.min(1, certain.stream()
            .filter(p -> "Defender".equals(p.position()) && p.minutesShare() != null)
            .mapToDouble(TeamAbsence::minutesShare).sum() / DEFENDERS);

        return 1 + (keeper ? Math.max(0, Math.min(1, keeperWeight)) : 0) + Math.max(0, Math.min(1, defenceWeight)) * defence;
    }

    private static PlayerSeasonStats find(TeamAbsence player, List<PlayerSeasonStats> stats) {
        return stats.stream()
            .filter(s -> player.playerId() != null && s.playerId() == player.playerId())
            .findFirst()
            .or(() -> stats.stream().filter(s -> s.name() != null && s.name().equalsIgnoreCase(player.player())).findFirst())
            .orElse(null);
    }
}
