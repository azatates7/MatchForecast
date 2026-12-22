package com.matchforecast.backendv2.models.common.match;

/**
 * Maçın bahis oranları (v1'deki MarketOdds).
 *
 * @param bookmakers Maç sonucu oranı bulunan bahis şirketi sayısı; 0 = oran yok
 * @param home Maç sonucu ev sahibi
 * @param draw Beraberlik
 * @param away Deplasman
 * @param over25 2,5 gol üstü
 * @param bttsYes Karşılıklı gol var
 * @param firstHalfHome İlk yarı ev sahibi
 * @param firstHalfDraw İlk yarı beraberlik
 * @param firstHalfAway İlk yarı deplasman
 */
public record MarketOdds(int bookmakers, MarketPrice home, MarketPrice draw, MarketPrice away, MarketPrice over25, MarketPrice bttsYes,
                         MarketPrice firstHalfHome, MarketPrice firstHalfDraw, MarketPrice firstHalfAway) {

    public static final MarketOdds EMPTY = new MarketOdds(0, null, null, null, null, null, null, null, null);
}
