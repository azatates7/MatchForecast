package com.matchforecast.backendv2.models.common.match;

/**
 * Oyuncunun maç puanı; v1'deki PlayerRating (aynı alanlar).
 *
 * @param playerId Oyuncu numarası
 * @param name Ad
 * @param photo Fotoğraf
 * @param position Goalkeeper / Defender / Midfielder / Attacker
 * @param number Forma numarası
 * @param minutes Oynadığı dakika
 * @param rating Puan (bir ondalık); oynadı ama puanı yoksa null
 * @param substitute Oyuna sonradan girdi mi
 * @param captain Kaptan mı
 * @param goals Gol
 * @param assists Asist
 * @param subbedOff Oyundan çıktığı dakika
 * @param subbedOn Oyuna girdiği dakika
 * @param sentOff Atıldı mı
 */
public record PlayerRating(Integer playerId, String name, String photo, String position, Integer number, Integer minutes, Double rating,
                           boolean substitute, boolean captain, int goals, int assists, Integer subbedOff, Integer subbedOn, boolean sentOff) {

    public PlayerRating withSubstitute(boolean value) {
        return new PlayerRating(playerId, name, photo, position, number, minutes, rating, value, captain, goals, assists, subbedOff, subbedOn, sentOff);
    }

    public PlayerRating withName(String value) {
        return new PlayerRating(playerId, value, photo, position, number, minutes, rating, substitute, captain, goals, assists, subbedOff, subbedOn,
            sentOff);
    }

    public PlayerRating withMarks(Integer off, Integer on, boolean sent) {
        return new PlayerRating(playerId, name, photo, position, number, minutes, rating, substitute, captain, goals, assists, off, on, sent);
    }
}
