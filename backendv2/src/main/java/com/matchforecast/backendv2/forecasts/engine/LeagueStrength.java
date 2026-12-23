package com.matchforecast.backendv2.forecasts.engine;

import java.util.Map;

/**
 * Farklı liglerden takımların Elo puanını karşılaştırmak için lig farkı (kupa ve Avrupa maçları; SeasonRatings); v1'deki LeagueStrength ile aynı değerler.
 * - Elo her ligin kendi içinde hesaplanır (ortalama 1500); farklı liglerdeki 1500'ler aynı güç değildir.
 * - Üst lig değerleri 2025-26 ve 2026-27 UEFA maçlarından ölçüldü (936 maç), Premier League = 0. Yılda bir v1 ile birlikte gözden geçirmek yeterlidir.
 * - Alt ligler kendi ülkesinin üst liginden LOWER_LEAGUES'taki puan kadar zayıf sayılır (aynı iki sezonun ulusal kupalarındaki 531 maç).
 * - Liglerin adları v1'deki LeagueStrength'te yazar.
 */
public final class LeagueStrength {

    private static final Map<Integer, Double> TOP_LEAGUES = Map.ofEntries(
        Map.entry(39, 0.0), Map.entry(140, -120.0), Map.entry(135, -150.0), Map.entry(78, -100.0), Map.entry(61, -120.0),
        Map.entry(94, -140.0), Map.entry(144, -200.0), Map.entry(203, -240.0), Map.entry(88, -290.0), Map.entry(119, -190.0),
        Map.entry(271, -230.0), Map.entry(197, -250.0), Map.entry(106, -250.0), Map.entry(103, -270.0), Map.entry(345, -290.0),
        Map.entry(218, -330.0), Map.entry(207, -330.0), Map.entry(210, -350.0), Map.entry(318, -350.0), Map.entry(419, -350.0),
        Map.entry(286, -370.0), Map.entry(333, -370.0), Map.entry(179, -390.0), Map.entry(113, -390.0), Map.entry(283, -390.0),
        Map.entry(172, -410.0), Map.entry(383, -430.0));

    // Alt lig numarası => aynı ülkenin üst ligi ve ondan farkı.
    private static final Map<Integer, Lower> LOWER_LEAGUES = Map.ofEntries(
        Map.entry(204, new Lower(203, 275)), Map.entry(205, new Lower(203, 350)), Map.entry(552, new Lower(203, 400)),
        Map.entry(553, new Lower(203, 400)), Map.entry(554, new Lower(203, 400)), Map.entry(1027, new Lower(203, 400)),
        Map.entry(40, new Lower(39, 225)), Map.entry(41, new Lower(39, 275)), Map.entry(42, new Lower(39, 325)),
        Map.entry(43, new Lower(39, 500)), Map.entry(141, new Lower(140, 150)), Map.entry(435, new Lower(140, 200)),
        Map.entry(436, new Lower(140, 200)), Map.entry(136, new Lower(135, 125)), Map.entry(138, new Lower(135, 300)),
        Map.entry(942, new Lower(135, 300)), Map.entry(943, new Lower(135, 300)), Map.entry(79, new Lower(78, 125)),
        Map.entry(80, new Lower(78, 300)), Map.entry(62, new Lower(61, 125)), Map.entry(63, new Lower(61, 225)),
        Map.entry(89, new Lower(88, 200)));

    private LeagueStrength() {
    }

    private record Lower(int top, double gap) {
    }

    /**
     * @param leagueId API-Football lig numarası
     * @return Listedeki üst liglerden biriyse true
     */
    public static boolean isTop(int leagueId) {
        return TOP_LEAGUES.containsKey(leagueId);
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

        Lower lower = LOWER_LEAGUES.get(leagueId);

        return lower == null ? null : Double.valueOf(TOP_LEAGUES.get(lower.top()) - lower.gap());
    }
}
