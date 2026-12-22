package com.matchforecast.backendv2.models.common.match;

import java.util.List;

/**
 * Maçın grubunun puan durumu (v1'deki LeagueStandings).
 *
 * @param league Lig adı
 * @param group Grup adı (lig adını tekrarlıyorsa null)
 * @param rows Satırlar (sıraya göre)
 * @param live Canlı skorlar işlendi mi
 */
public record LeagueStandings(String league, String group, List<StandingRow> rows, boolean live) {
}
