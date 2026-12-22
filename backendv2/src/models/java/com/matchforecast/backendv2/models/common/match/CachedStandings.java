package com.matchforecast.backendv2.models.common.match;

import java.util.List;

/**
 * Önbellekteki puan durumu: ligin tüm grupları (v1'deki CachedStandings).
 *
 * @param league Lig adı
 * @param groups Gruplar
 */
public record CachedStandings(String league, List<StandingGroup> groups) {
}
