package com.matchforecast.backendv2.models.common.match;

/**
 * @param home Ev sahibi
 * @param away Deplasman
 */
public record MatchStatistics(TeamMatchStats home, TeamMatchStats away) {
}
