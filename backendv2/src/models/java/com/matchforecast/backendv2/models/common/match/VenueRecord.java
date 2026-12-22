package com.matchforecast.backendv2.models.common.match;

/**
 * Puan durumundaki iç saha / deplasman bölümü (v1'deki VenueRecord).
 *
 * @param played Oynanan
 * @param goalsFor Atılan
 * @param goalsAgainst Yenilen
 */
public record VenueRecord(int played, int goalsFor, int goalsAgainst) {
}
