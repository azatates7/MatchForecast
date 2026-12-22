package com.matchforecast.backendv2.models.common.match;

/**
 * İlk 11'deki oyuncu (v1'deki LineupPlayer).
 *
 * @param name Ad
 * @param number Forma numarası
 * @param position Goalkeeper / Defender / Midfielder / Attacker
 * @param playerId Oyuncu numarası
 * @param photo Fotoğraf adresi
 */
public record LineupPlayer(String name, Integer number, String position, Integer playerId, String photo) {
}
