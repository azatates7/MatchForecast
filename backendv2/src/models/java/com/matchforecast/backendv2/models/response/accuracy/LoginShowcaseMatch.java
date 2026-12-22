package com.matchforecast.backendv2.models.response.accuracy;

import java.time.OffsetDateTime;

import com.matchforecast.backendv2.models.response.match.MatchSettlementResponse;

/**
 * @param fixtureId Maç numarası
 * @param kickoff Başlama zamanı
 * @param league Lig
 * @param homeTeam Ev sahibi
 * @param awayTeam Deplasman
 * @param settlement Maç sayfasındaki "Tahmin nasıl sonuçlandı ?" ile aynı
 */
public record LoginShowcaseMatch(int fixtureId, OffsetDateTime kickoff, String league, String homeTeam, String awayTeam,
                                 MatchSettlementResponse settlement) {
}
