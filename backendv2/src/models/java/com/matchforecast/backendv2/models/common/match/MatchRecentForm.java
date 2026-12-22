package com.matchforecast.backendv2.models.common.match;

/**
 * V1'deki MatchRecentForm.
 *
 * @param home Ev sahibinin son maçları
 * @param away Deplasmanın son maçları
 */
public record MatchRecentForm(TeamRecentForm home, TeamRecentForm away) {
}
