package com.matchforecast.backendv2.forecasts.engine;

import java.util.Map;

/**
 * Farklı liglerden takımların Elo puanını karşılaştırmak için lig farkı (kupa ve Avrupa maçları; SeasonRatings); v1'deki LeagueStrength ile aynı değerler.
 * - Elo her ligin kendi içinde hesaplanır (ortalama 1500); farklı liglerdeki 1500'ler aynı güç değildir.
 * - Üst lig değerleri UEFA maçlarından ölçüldü, Premier League = 0. Yılda bir v1 ile birlikte gözden geçirmek yeterlidir.
 * - İkinci ligler, aynı ülkenin üst liginden SECOND_TIER_GAP puan zayıf sayılır.
 */
public final class LeagueStrength {

    public static final double SECOND_TIER_GAP = 250;

    private static final Map<Integer, Double> TOP_LEAGUES = Map.of(39, 0.0, 140, -120.0, 135, -150.0, 78, -100.0, 61, -120.0, 94, -140.0,
        144, -200.0, 203, -240.0, 88, -290.0);

    // İkinci lig numarası ve aynı ülkenin üst ligi.
    private static final Map<Integer, Integer> SECOND_TIERS = Map.of(40, 39, 141, 140, 136, 135, 79, 78, 62, 61, 204, 203, 89, 88);

    private LeagueStrength() {
    }

    /**
     * @param leagueId API-Football lig numarası
     * @return Premier League'e göre Elo farkı; lig bilinmiyorsa null (kupa beklentisi hesaplanmaz)
     */
    public static Double offset(int leagueId) {
        Double top = TOP_LEAGUES.get(leagueId);
        if (top != null) {
            return top;
        }

        Integer parent = SECOND_TIERS.get(leagueId);

        return parent == null ? null : Double.valueOf(TOP_LEAGUES.get(parent) - SECOND_TIER_GAP);
    }
}
