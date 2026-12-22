package com.matchforecast.backendv2.models.common.forecast;

import java.util.List;

/**
 * @param playerId Oyuncu numarası
 * @param name Ad
 * @param starts İlk 11'de başladığı maç
 * @param teamMatches Takımın maç sayısı
 * @param goals Gol
 * @param assists Asist
 * @param rating Ortalama puan; yoksa null
 * @param roles Lideri olduğu alanlar (KeyPlayers.TOP_*); yoksa null
 */
public record KeyPlayer(int playerId, String name, int starts, int teamMatches, int goals, int assists, Double rating, List<String> roles) {
}
