package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;

/**
 * Eşleştirme sayıları; v1'deki TransfermarktLinkStatus.
 *
 * @param teams Kulüp (farklı Transfermarkt numarası)
 * @param players Oyuncu
 * @param importedAt Son içe aktarma; hiç yoksa null
 */
public record TransfermarktStatusResponse(int teams, int players, OffsetDateTime importedAt) {
}
