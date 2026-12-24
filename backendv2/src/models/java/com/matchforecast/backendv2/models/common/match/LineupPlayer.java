package com.matchforecast.backendv2.models.common.match;

/**
 * İlk 11'deki oyuncu (v1'deki LineupPlayer).
 *
 * @param name Ad
 * @param number Forma numarası
 * @param position Goalkeeper / Defender / Midfielder / Attacker
 * @param playerId Oyuncu numarası
 * @param photo Fotoğraf adresi
 * @param rating Takımıyla bu sezonki maç başına ortalama puanı; saklanmaz, okunurken eklenir (LineupRatings)
 */
public record LineupPlayer(String name, Integer number, String position, Integer playerId, String photo, Double rating) {

    /**
     * Puanı bilinmeyen oyuncu.
     */
    public LineupPlayer(String name, Integer number, String position, Integer playerId, String photo) {
        this(name, number, position, playerId, photo, null);
    }

    /**
     * @param average Ortalama puan
     * @return Puanı değiştirilmiş kopya
     */
    public LineupPlayer withRating(Double average) {
        return new LineupPlayer(name, number, position, playerId, photo, average);
    }
}
