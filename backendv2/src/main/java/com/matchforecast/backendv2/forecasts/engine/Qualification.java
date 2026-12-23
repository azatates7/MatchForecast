package com.matchforecast.backendv2.forecasts.engine;

import java.time.Duration;
import java.util.List;
import java.util.Locale;
import java.util.Set;

import com.matchforecast.backendv2.matches.MatchDataParsers;
import com.matchforecast.backendv2.models.common.forecast.OutcomeProbabilities;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * Kupada turu geçme olasılığı (OutcomeProbabilities.qualifyHome / qualifyAway); v1'deki Qualification ile aynı kural.
 * - 90 dakika: tahminin skor tablosu; rövanşta ilk maçın averajı eklenir.
 * - Eşitlikte 30 dakika uzatma (gol beklentisinin üçte biri), o da eşitse penaltılar yarı yarıya: ölçülen 229 seride ev sahibi 115, deplasman 114 kez kazandı.
 * - Yalnızca turu belirleyen maçta hesaplanır; iki ayaklı eşleşmenin ilk maçında ve lig / grup maçında null.
 */
public final class Qualification {

    private static final double EXTRA_TIME_SHARE = 1 / 3.0;

    // UEFA turnuvaları: final dışındaki eleme turları iki maçlıdır.
    private static final Set<Integer> TWO_LEGGED = Set.of(2, 3, 848);

    // Yalnızca yarı finali iki maçlı kupalar: Copa del Rey, Coppa Italia, İngiltere Lig Kupası.
    private static final Set<Integer> TWO_LEGGED_SEMI_FINALS = Set.of(143, 137, 48);

    // Turu tek maçta belirlenen kupalar: Türkiye, FA Cup, DFB Pokal, Fransa Kupası.
    private static final Set<Integer> SINGLE_MATCH = Set.of(206, 45, 81, 66);

    private static final Duration SAME_MATCH = Duration.ofMinutes(30);

    private Qualification() {
    }

    /**
     * İki maçlı UEFA eşleşmesi mi ? Final tek maçtır.
     *
     * @param match Maç
     * @return Şampiyonlar Ligi, Avrupa Ligi ya da Konferans Ligi'nde final dışındaki eleme turuysa true
     */
    public static boolean isTwoLegged(MatchSummary match) {
        return match.leagueId() != null && TWO_LEGGED.contains(match.leagueId()) && TeamForms.isKnockout(match.round())
            && !"Final".equalsIgnoreCase(match.round());
    }

    /**
     * Eşleşmenin rövanşı daha oynanacak mı (bu maç ilk maç mı) ?
     *
     * @param match Maç
     * @param homeNext Ev sahibinin sonraki maçları; bu maçın kendisi listede olabilir, sayılmaz
     * @return Aynı rakiple aynı turnuvada daha sonra bir maç varsa true
     */
    public static boolean secondLegAhead(MatchSummary match, List<TeamNextMatch> homeNext) {
        return homeNext.stream().anyMatch(m -> m.kickoff().isAfter(match.kickoff().plus(SAME_MATCH))
            && m.opponent() != null && m.opponent().equalsIgnoreCase(match.awayTeam())
            && m.competition() != null && m.competition().equalsIgnoreCase(match.league()));
    }

    /**
     * Maç turu belirliyor mu ?
     *
     * @param match Maç
     * @param firstLeg Eşleşmenin ilk maçı (TeamForms.firstLeg); yoksa null
     * @param homeNext Ev sahibinin sonraki maçları (rövanş burada görünürse bu maç ilk maçtır)
     * @return Tur bu maçta belli olacaksa true
     */
    public static boolean decides(MatchSummary match, TeamRecentMatch firstLeg, List<TeamNextMatch> homeNext) {
        if (!TeamForms.isKnockout(match.round()) || !Boolean.FALSE.equals(MatchDataParsers.isLeagueRound(match.round()))
            || match.round().toLowerCase(Locale.ROOT).contains("3rd place")) {
            return false;
        }

        if (secondLegAhead(match, homeNext)) {
            return false;
        }

        if (firstLeg != null && firstLeg.goalsFor() != null && firstLeg.goalsAgainst() != null) {
            return true;
        }

        Integer league = match.leagueId();
        if (league == null) {
            return false;
        }

        return VenueEffect.isSuperCup(league) || SINGLE_MATCH.contains(league)
            || (TWO_LEGGED.contains(league) && "Final".equalsIgnoreCase(match.round()))
            || (TWO_LEGGED_SEMI_FINALS.contains(league) && !"Semi-finals".equalsIgnoreCase(match.round()));
    }

    /**
     * Ev sahibinin turu geçme olasılığı.
     *
     * @param home Ev sahibinin 90 dakikalık gol beklentisi
     * @param away Deplasman takımının 90 dakikalık gol beklentisi
     * @param rho Skor tablosu düzeltmesi
     * @param lead Ev sahibinin ilk maçtaki averajı (gerideyse eksi); tek maçta 0
     * @return 0 ile 1 arası olasılık
     */
    public static double home(double home, double away, double rho, int lead) {
        double wins = 0;
        double level = 0;
        for (ScoreMatrix.Cell cell : new ScoreMatrix(home, away, Math.max(-0.2, Math.min(0, rho))).cells()) {
            int difference = cell.home() - cell.away() + lead;
            if (difference > 0) {
                wins += cell.probability();
            } else if (difference == 0) {
                level += cell.probability();
            }
        }

        ForecastModels.ThreeWay extra = new ScoreMatrix(home * EXTRA_TIME_SHARE, away * EXTRA_TIME_SHARE, 0).outcome();

        return wins + level * (extra.home() + extra.draw() / 2);
    }

    /**
     * Olasılıklara turu geçme yüzdelerini ekler.
     *
     * @param outcomes Maçın olasılıkları
     * @param home Ev sahibinin turu geçme olasılığı
     * @return Yüzdeler 1 ile 99 arasında, toplamı 100
     */
    public static OutcomeProbabilities apply(OutcomeProbabilities outcomes, double home) {
        int percent = Math.max(1, Math.min(99, PoissonMath.toPercent(home)));

        return outcomes.withQualify(percent, 100 - percent);
    }
}
