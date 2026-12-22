package com.matchforecast.backendv2.models.common.match;

import java.util.List;

/**
 * Takımın ilk 11'i (v1'deki TeamLineup).
 *
 * @param team Takım
 * @param formation Diziliş (ör. "4-2-3-1")
 * @param players 11 oyuncu
 * @param kind Official (resmi) / Probable (muhtemel)
 * @param coach Teknik direktör
 * @param substitutes Resmi maç kadrosundaki yedekler; muhtemel 11'de ya da API yedek vermediyse null
 */
public record TeamLineup(String team, String formation, List<LineupPlayer> players, String kind, String coach, List<LineupPlayer> substitutes) {

    public static final String OFFICIAL = "Official";
    public static final String PROBABLE = "Probable";

    /**
     * Yedekleri bilinmeyen kadro.
     */
    public TeamLineup(String team, String formation, List<LineupPlayer> players, String kind, String coach) {
        this(team, formation, players, kind, coach, null);
    }
}
