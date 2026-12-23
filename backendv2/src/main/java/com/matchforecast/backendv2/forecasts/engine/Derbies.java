package com.matchforecast.backendv2.forecasts.engine;

import java.util.Set;

/**
 * Büyük rekabetler (API-Football takım numaralarıyla); v1'deki Derbies ile aynı liste. Bu maçlarda sarı kart beklentisi derbyCardFactor kadar artar.
 * - Ölçüm (beş lig, 2025-26 ve 2026-27, 67 maç): sarı kart beklenenin yaklaşık 1,33 katı; örnek az olduğu için katsayı 1,25'e çekildi. Gol beklentisi değişmiyor.
 * - Yalnızca aynı şehirden olmak yetmez: aynı şehrin takımlarında (116 maç) fark ölçüm hatasının içinde kaldı.
 */
public final class Derbies {

    private static final Set<Pair> PAIRS = Set.of(
        // Türkiye: Galatasaray 645, Fenerbahçe 611, Beşiktaş 549, Trabzonspor 998
        new Pair(645, 611), new Pair(645, 549), new Pair(611, 549), new Pair(998, 645), new Pair(998, 611), new Pair(998, 549),
        // İngiltere: Man. United 33, Liverpool 40, Arsenal 42, Everton 45, Tottenham 47, Chelsea 49, Man. City 50, Leeds 63, Newcastle 34, Sunderland 746
        new Pair(33, 40), new Pair(33, 50), new Pair(33, 63), new Pair(40, 45),
        new Pair(42, 47), new Pair(42, 49), new Pair(47, 49), new Pair(34, 746),
        // İspanya: Barcelona 529, Atletico 530, Athletic Club 531, Sevilla 536, Espanyol 540, Real Madrid 541, Real Betis 543, Real Sociedad 548
        new Pair(529, 541), new Pair(530, 541), new Pair(529, 540), new Pair(536, 543), new Pair(531, 548),
        // İtalya: Lazio 487, Milan 489, Juventus 496, Roma 497, Fiorentina 502, Inter 505
        new Pair(489, 505), new Pair(487, 497), new Pair(496, 505), new Pair(496, 502),
        // Almanya: Bayern 157, Dortmund 165, Schalke 174, Hamburg 175, St. Pauli 186
        new Pair(157, 165), new Pair(165, 174), new Pair(175, 186),
        // Fransa: Lille 79, Lyon 80, Marseille 81, Paris SG 85, Lens 116, Saint-Etienne 1063
        new Pair(81, 85), new Pair(80, 1063), new Pair(79, 116),
        // Hollanda: Ajax 194, PSV 197, Feyenoord 209; Portekiz: Benfica 211, Porto 212, Sporting 228
        new Pair(194, 209), new Pair(194, 197), new Pair(197, 209), new Pair(211, 212), new Pair(211, 228), new Pair(212, 228),
        // Belçika: Anderlecht 554, Club Brugge 569, Standard 733; İskoçya: Celtic 247, Rangers 257, Hibernian 249, Hearts 254
        new Pair(554, 569), new Pair(554, 733), new Pair(247, 257), new Pair(249, 254),
        // Yunanistan: Olympiakos 553, AEK 575, Panathinaikos 617, PAOK 619
        new Pair(553, 617), new Pair(553, 575), new Pair(575, 617), new Pair(553, 619));

    private Derbies() {
    }

    private record Pair(int first, int second) {
    }

    /**
     * @param homeTeamId Ev sahibinin takım numarası; null olabilir
     * @param awayTeamId Deplasman takımının takım numarası; null olabilir
     * @return İki takımın maçı büyük rekabetse true
     */
    public static boolean isDerby(Integer homeTeamId, Integer awayTeamId) {
        return homeTeamId != null && awayTeamId != null
            && (PAIRS.contains(new Pair(homeTeamId, awayTeamId)) || PAIRS.contains(new Pair(awayTeamId, homeTeamId)));
    }
}
