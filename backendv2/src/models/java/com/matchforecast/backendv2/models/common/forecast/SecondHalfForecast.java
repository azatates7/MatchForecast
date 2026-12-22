package com.matchforecast.backendv2.models.common.forecast;

import java.math.BigDecimal;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.match.MatchStatistics;

/**
 * İkinci yarı analizi: devre arasında bir kez üretilir, sonra değiştirilmez (tahmindeki "secondHalf"); v1'deki SecondHalfForecast. Yüzdeler 0-100 tam sayı.
 *
 * @param generatedAt Üretildiği an
 * @param halftimeHome Üretildiği andaki ilk yarı skoru (ev sahibi)
 * @param halftimeAway Üretildiği andaki ilk yarı skoru (deplasman)
 * @param expectedHomeGoals İkinci yarıda ev sahibinin beklenen golü
 * @param expectedAwayGoals İkinci yarıda deplasmanın beklenen golü
 * @param goalYes İkinci yarıda en az bir gol
 * @param over15 İkinci yarıda 2 veya daha fazla gol
 * @param finalHome Maç sonu ev sahibi kazanır
 * @param finalDraw Maç sonu beraberlik
 * @param finalAway Maç sonu deplasman kazanır
 * @param bothTeamsScore Maç sonunda iki takımın da gol atmış olması
 * @param likelyFinalScores En olası 3 maç sonu skoru
 * @param nextGoalHome Sonraki golü ev sahibi atar
 * @param nextGoalAway Sonraki golü deplasman atar
 * @param noMoreGoals Maçta başka gol olmaz
 * @param expectedCorners İkinci yarıda beklenen korner
 * @param cornersLine Korner çizgisi
 * @param cornersOver Korner çizgisinin üstü
 * @param expectedYellowCards İkinci yarıda beklenen sarı kart
 * @param yellowCardsLine Sarı kart çizgisi
 * @param yellowCardsOver Sarı kart çizgisinin üstü
 * @param summary Kısa özet (Türkçe ve İngilizce)
 * @param firstHalf Analizde kullanılan ilk yarı istatistikleri; alınamadıysa null
 */
public record SecondHalfForecast(OffsetDateTime generatedAt, int halftimeHome, int halftimeAway, double expectedHomeGoals, double expectedAwayGoals,
                                 int goalYes, int over15, int finalHome, int finalDraw, int finalAway, int bothTeamsScore,
                                 List<ScoreChance> likelyFinalScores, int nextGoalHome, int nextGoalAway, int noMoreGoals, double expectedCorners,
                                 BigDecimal cornersLine, int cornersOver, double expectedYellowCards, BigDecimal yellowCardsLine, int yellowCardsOver,
                                 LocalizedText summary, MatchStatistics firstHalf) {
}
