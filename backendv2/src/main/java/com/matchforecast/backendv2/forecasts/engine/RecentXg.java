package com.matchforecast.backendv2.forecasts.engine;

import java.time.OffsetDateTime;
import java.util.Comparator;
import java.util.List;
import java.util.function.IntFunction;

import com.matchforecast.backendv2.matches.MatchDetails.MatchXg;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * Takımın son 5 resmi maçının xG ortalaması (kayan pencere); v1'deki RecentXg ile aynı kurallar.
 * - Pencere: form tablosundaki maçlardan, bu maçtan önce oynanmış en yeni 5'i (lig, kupa ve Avrupa karışık).
 * - xG vermeyen maç ortalamaya girmez; en az MIN_MATCHES maçın verisi yoksa null, değer uydurulmaz.
 * Hesap modele ve gol beklentisine girmez; yalnızca gösterilir.
 */
public final class RecentXg {

    public static final int WINDOW = 5;
    public static final int MIN_MATCHES = 3;

    private RecentXg() {
    }

    /**
     * @param scored Takımın ürettiği ortalama xG
     * @param conceded Rakibe verdiği ortalama xG
     * @param matches Ortalamaya giren maç sayısı
     */
    public record Result(double scored, double conceded, int matches) {
    }

    /**
     * Takımın son maçlarından xG ortalamasını hesaplar.
     *
     * @param teamId Takım numarası
     * @param before Bu andan önce oynanmış maçlar sayılır (maçın başlama saati)
     * @param recent Takımın son maçları (sıra önemsiz)
     * @param load Maç numarasından iki takımın xG'sini getirir (alınamazsa null)
     * @return Ortalama; yeterli veri yoksa null
     */
    public static Result average(int teamId, OffsetDateTime before, List<TeamRecentMatch> recent, IntFunction<MatchXg> load) {
        List<TeamRecentMatch> window = recent.stream()
            .filter(match -> match.fixtureId() > 0 && match.kickoff().isBefore(before))
            .sorted(Comparator.comparing(TeamRecentMatch::kickoff).reversed())
            .limit(WINDOW)
            .toList();
        double scored = 0;
        double conceded = 0;
        int count = 0;
        for (TeamRecentMatch match : window) {
            MatchXg xg = load.apply(match.fixtureId());
            if (xg == null || xg.homeXg() == null || xg.awayXg() == null) {
                continue;
            }

            if (xg.homeTeamId() == teamId) {
                scored += xg.homeXg();
                conceded += xg.awayXg();
                count++;
            } else if (xg.awayTeamId() == teamId) {
                scored += xg.awayXg();
                conceded += xg.homeXg();
                count++;
            }
        }

        return count < MIN_MATCHES ? null : new Result(PoissonMath.round(scored / count, 2), PoissonMath.round(conceded / count, 2), count);
    }
}
