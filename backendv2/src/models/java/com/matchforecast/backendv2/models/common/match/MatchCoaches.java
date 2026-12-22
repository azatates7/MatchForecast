package com.matchforecast.backendv2.models.common.match;

/**
 * V1'deki MatchCoaches.
 *
 * @param home Ev sahibinin teknik direktörü
 * @param away Deplasmanın teknik direktörü
 */
public record MatchCoaches(String home, String away) {
}
