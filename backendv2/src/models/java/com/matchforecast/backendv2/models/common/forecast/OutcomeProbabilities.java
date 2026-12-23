package com.matchforecast.backendv2.models.common.forecast;

import java.util.List;

/**
 * Maç sonucu olasılıkları (%); home + draw + away her zaman 100.
 *
 * @param home Ev sahibi kazanır
 * @param draw Beraberlik
 * @param away Deplasman kazanır
 * @param bttsYes Karşılıklı gol var
 * @param firstHalfHome İlk yarı ev; ilk yarı beklentisi yoksa null
 * @param firstHalfDraw İlk yarı beraberlik
 * @param firstHalfAway İlk yarı deplasman
 * @param penaltyYes En az bir penaltı; penaltı beklentisi yoksa null
 * @param likelyScores En olası 3 skor
 * @param likelyFirstHalfScores En olası 3 ilk yarı skoru; ilk yarı beklentisi yoksa null
 * @param qualifyHome Turu belirleyen kupa maçında ev sahibinin turu geçme olasılığı, uzatma ve penaltılar dahil (Qualification); diğer maçlarda null
 * @param qualifyAway Deplasman takımının turu geçme olasılığı
 */
public record OutcomeProbabilities(int home, int draw, int away, int bttsYes, Integer firstHalfHome, Integer firstHalfDraw, Integer firstHalfAway,
                                   Integer penaltyYes, List<ScoreChance> likelyScores, List<ScoreChance> likelyFirstHalfScores,
                                   Integer qualifyHome, Integer qualifyAway) {

    /**
     * Turu belirlemeyen maç.
     */
    public OutcomeProbabilities(int home, int draw, int away, int bttsYes, Integer firstHalfHome, Integer firstHalfDraw, Integer firstHalfAway,
                                Integer penaltyYes, List<ScoreChance> likelyScores, List<ScoreChance> likelyFirstHalfScores) {
        this(home, draw, away, bttsYes, firstHalfHome, firstHalfDraw, firstHalfAway, penaltyYes, likelyScores, likelyFirstHalfScores, null, null);
    }

    /**
     * İlk yarı yüzdeleri değiştirilmiş kopya (piyasa harmanı için).
     *
     * @param percents Yeni ilk yarı yüzdeleri
     * @return Kopya
     */
    public OutcomeProbabilities withFirstHalf(int[] percents) {
        return new OutcomeProbabilities(home, draw, away, bttsYes, percents[0], percents[1], percents[2], penaltyYes, likelyScores,
            likelyFirstHalfScores, qualifyHome, qualifyAway);
    }

    /**
     * Turu geçme yüzdeleri eklenmiş kopya.
     *
     * @param newHome Ev sahibinin yüzdesi
     * @param newAway Deplasman takımının yüzdesi
     * @return Kopya
     */
    public OutcomeProbabilities withQualify(int newHome, int newAway) {
        return new OutcomeProbabilities(home, draw, away, bttsYes, firstHalfHome, firstHalfDraw, firstHalfAway, penaltyYes, likelyScores,
            likelyFirstHalfScores, newHome, newAway);
    }
}
