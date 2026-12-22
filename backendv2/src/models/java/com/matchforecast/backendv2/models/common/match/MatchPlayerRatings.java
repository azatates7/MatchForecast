package com.matchforecast.backendv2.models.common.match;

import java.util.List;

/**
 * V1'deki MatchPlayerRatings: dizilişler yalnızca ilk 11 resmi kadro sırasıyla dizildiyse verilir.
 *
 * @param home Ev sahibi
 * @param away Deplasman
 * @param homeFormation Ev sahibi dizilişi
 * @param awayFormation Deplasman dizilişi
 */
public record MatchPlayerRatings(List<PlayerRating> home, List<PlayerRating> away, String homeFormation, String awayFormation) {
}
