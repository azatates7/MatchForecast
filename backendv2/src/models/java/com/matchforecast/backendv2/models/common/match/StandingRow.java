package com.matchforecast.backendv2.models.common.match;

/**
 * Puan durumu satırı (v1'deki StandingRow; canlı alanlar ekranda kullanılır, burada hep null).
 *
 * @param rank Sıra
 * @param teamId Takım numarası
 * @param team Takım
 * @param logo Logo adresi
 * @param played Oynanan
 * @param win Galibiyet
 * @param draw Beraberlik
 * @param lose Mağlubiyet
 * @param goalsFor Atılan
 * @param goalsAgainst Yenilen
 * @param goalsDiff Averaj
 * @param points Puan
 * @param form Son maçlar (ör. "WWDLW")
 * @param description Bölge (ör. "Champions League")
 * @param liveScore Canlı skor
 * @param liveVs Canlı rakip
 * @param liveMinute Canlı dakika
 * @param rankChange Canlı sıra değişimi
 * @param home İç saha
 * @param away Deplasman
 */
public record StandingRow(int rank, Integer teamId, String team, String logo, int played, int win, int draw, int lose, int goalsFor, int goalsAgainst,
                          int goalsDiff, int points, String form, String description, String liveScore, String liveVs, Integer liveMinute,
                          Integer rankChange, VenueRecord home, VenueRecord away) {
}
