package com.matchforecast.backendv2.models.response.match;

import java.math.BigDecimal;
import java.util.List;

/**
 * Yanıt; v1'deki MatchSettlementResponse ile aynı alanlar.
 *
 * @param fixtureId Maç numarası
 * @param homeGoals Ev golü
 * @param awayGoals Deplasman golü
 * @param halfTimeHomeGoals İlk yarı ev golü
 * @param halfTimeAwayGoals İlk yarı deplasman golü
 * @param generatedAt Tahminin üretildiği an
 * @param beforeKickoff Tahmin maçtan önce mi üretildi (başlamadan en çok 1 saat sonra dahil)
 * @param withLineups Tahmin ilk 11'ler açıklandıktan sonra mı üretildi
 * @param expectedHome Beklenen ev golü
 * @param expectedAway Beklenen deplasman golü
 * @param picks Seçenekler ve sonuçları
 * @param hits Tutan seçenek sayısı
 * @param settled Sonuçlanan seçenek sayısı
 * @param firstHalf İlk yarı 1-X-2 sonucu
 * @param fullTime Maç sonu 1-X-2 sonucu
 */
public record MatchSettlementResponse(int fixtureId, int homeGoals, int awayGoals, Integer halfTimeHomeGoals, Integer halfTimeAwayGoals,
                                      String generatedAt, boolean beforeKickoff, boolean withLineups, BigDecimal expectedHome,
                                      BigDecimal expectedAway, List<SettledPick> picks, int hits, int settled, SettledOutcome firstHalf,
                                      SettledOutcome fullTime) {
}
