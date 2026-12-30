package com.matchforecast.backendv2.matches;

/**
 * Oyuncu görseli adresi; v1'deki FootballIds.PlayerPhoto ile aynı kural. Bzzoiro'dan gelen kayıtların numarası 1.000.000.000'dan başlar.
 */
final class FootballMedia {

    private static final int BZZOIRO_OFFSET = 1_000_000_000;

    private FootballMedia() {
    }

    /**
     * @param playerId Oyuncu numarası
     * @return Fotoğraf adresi; numara yoksa null
     */
    static String playerPhoto(Integer playerId) {
        if (playerId == null) {
            return null;
        }

        return playerId >= BZZOIRO_OFFSET
            ? "https://sports.bzzoiro.com/img/player/" + (playerId - BZZOIRO_OFFSET) + "/"
            : "https://media.api-sports.io/football/players/" + playerId + ".png";
    }
}
