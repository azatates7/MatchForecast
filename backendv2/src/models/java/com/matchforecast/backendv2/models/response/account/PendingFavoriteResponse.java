package com.matchforecast.backendv2.models.response.account;

import java.time.OffsetDateTime;

/**
 * Zil panelindeki favori; v1'deki PendingFavorite.
 *
 * @param fixtureId Maç numarası
 * @param homeTeam Ev sahibi
 * @param awayTeam Deplasman
 * @param kickoff Başlama zamanı (İstanbul ofsetiyle)
 * @param lineupsStatus Kadro bildirimi: sent / pending / off
 * @param kickoffStatus Başlama bildirimi: sent / pending / off
 */
public record PendingFavoriteResponse(int fixtureId, String homeTeam, String awayTeam, OffsetDateTime kickoff, String lineupsStatus,
                                      String kickoffStatus) {
}
