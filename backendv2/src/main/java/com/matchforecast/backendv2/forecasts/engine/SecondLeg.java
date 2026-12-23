package com.matchforecast.backendv2.forecasts.engine;

import java.util.List;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * İki maçlı UEFA eşleşmesinin rövanşı (Şampiyonlar Ligi, Avrupa Ligi, Konferans Ligi; ön elemeden yarı finale kadar); v1'deki SecondLeg ile aynı kural.
 * - İlk maçta geride kalan takım rövanşta daha çok gol atar: 90 dakikalık beklentisi secondLegWeight (0,15) kadar artar. Öndeki takımınki değişmez.
 * - İlk maç berabere bittiyse, finalde, lig aşamasında, ilk maçta ve diğer kupalarda etkisi yoktur.
 * - Ölçüm: 181 rövanşta geride kalan takım beklenenin 1,26 ± 0,08 katı gol attı, öndeki 1,02 katı. Örnek küçük olduğu için etkinin yaklaşık yarısı kullanılır.
 */
public final class SecondLeg {

    private static final Factors NONE = new Factors(1, 1);

    private SecondLeg() {
    }

    /**
     * Rövanşta takımların gol beklentisinin çarpanları.
     *
     * @param home Ev sahibinin çarpanı
     * @param away Deplasman takımının çarpanı
     */
    public record Factors(double home, double away) {
    }

    /**
     * @param match Maç
     * @param firstLeg Eşleşmenin ilk maçı, ev sahibinin gözünden (TeamForms.firstLeg); yoksa null
     * @param homeNext Ev sahibinin sonraki maçları (rövanş burada görünürse bu maç ilk maçtır)
     * @param weight Artış oranı (secondLegWeight)
     * @return Çarpanlar; etki yoksa ikisi de 1
     */
    public static Factors factors(MatchSummary match, TeamRecentMatch firstLeg, List<TeamNextMatch> homeNext, double weight) {
        if (!Qualification.isTwoLegged(match) || firstLeg == null || firstLeg.goalsFor() == null || firstLeg.goalsAgainst() == null
            || firstLeg.goalsFor().equals(firstLeg.goalsAgainst()) || Qualification.secondLegAhead(match, homeNext)) {
            return NONE;
        }

        double factor = 1 + Math.max(0, Math.min(1, weight));

        return firstLeg.goalsFor() < firstLeg.goalsAgainst() ? new Factors(factor, 1) : new Factors(1, factor);
    }
}
