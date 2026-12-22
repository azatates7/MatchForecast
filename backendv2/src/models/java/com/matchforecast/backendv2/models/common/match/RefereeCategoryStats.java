package com.matchforecast.backendv2.models.common.match;

/**
 * V1'deki RefereeCategoryStats (alan adları ve sırası aynı).
 */
public record RefereeCategoryStats(String category, int matches, Double goalsPerMatch, Double yellowPerMatch, Double redPerMatch,
                                   Double penaltiesPerMatch, int strongerWins, int strongerDraws, int strongerLosses, Double strongerYellowPerMatch,
                                   Double weakerYellowPerMatch, Integer strongerPenalties, Integer weakerPenalties, int homeWins, int homeDraws,
                                   int homeLosses, Double homeYellowPerMatch, Double awayYellowPerMatch, Integer homePenalties, Integer awayPenalties) {
}
