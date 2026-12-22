package com.matchforecast.backendv2.models.common.match;

/**
 * Maç olayı; v1'deki MatchEvent.
 *
 * @param minute Dakika
 * @param extra Uzatma dakikası
 * @param side "home" / "away"
 * @param type EventTypes
 * @param player Golü atan, kartı gören, VAR kararının oyuncusu; değişiklikte giren
 * @param playerId Oyuncu numarası
 * @param related Asist yapan; değişiklikte çıkan
 * @param relatedId İlgili oyuncunun numarası
 * @param detail Kartın gerekçesi ya da VAR kararı
 * @param score Gol olaylarında o golden sonraki skor ("ev-dep")
 */
public record MatchEvent(int minute, Integer extra, String side, String type, String player, Integer playerId, String related, Integer relatedId,
                         String detail, String score) {

    public MatchEvent withScore(String newScore) {
        return new MatchEvent(minute, extra, side, type, player, playerId, related, relatedId, detail, newScore);
    }
}
