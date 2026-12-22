package com.matchforecast.backendv2.matches;

import java.util.Map;

import com.matchforecast.backendv2.models.common.match.MatchSummary;

/**
 * Misafirin görebileceği tek lig (API-Football'daki ülke ve lig adı); v1'deki GuestLeague ile aynı liste.
 * Bağlandığı ülkenin birinci ligi PopularLeagues'te varsa o lig, yoksa İngiltere / Premier League; ülke bilinmiyorsa Süper Lig (MatchAccess.guestLeague).
 *
 * @param country Ülke
 * @param league Lig
 */
public record GuestLeague(String country, String league) {

    public static final GuestLeague HOME = new GuestLeague("Turkey", "Süper Lig");
    public static final GuestLeague DEFAULT = new GuestLeague("England", "Premier League");

    // CF-IPCountry kodu (ISO 3166-1 alpha-2) ve o ülkenin popüler birinci ligi. Yeni lig eklenirse PopularLeagues'te de olmalı: gece analizi yalnızca oradaki ligleri hazırlar.
    static final Map<String, GuestLeague> BY_COUNTRY = Map.ofEntries(
        Map.entry("TR", HOME),
        Map.entry("GB", DEFAULT),
        Map.entry("DE", new GuestLeague("Germany", "Bundesliga")),
        Map.entry("NL", new GuestLeague("Netherlands", "Eredivisie")),
        Map.entry("ES", new GuestLeague("Spain", "La Liga")),
        Map.entry("IT", new GuestLeague("Italy", "Serie A")),
        Map.entry("FR", new GuestLeague("France", "Ligue 1")),
        Map.entry("PT", new GuestLeague("Portugal", "Primeira Liga")),
        Map.entry("BR", new GuestLeague("Brazil", "Serie A")),
        Map.entry("AR", new GuestLeague("Argentina", "Liga Profesional Argentina")),
        Map.entry("US", new GuestLeague("USA", "Major League Soccer")),
        Map.entry("MX", new GuestLeague("Mexico", "Liga MX")));

    /**
     * @return Frontend anahtarı: "Germany / Bundesliga"
     */
    public String key() {
        return country + " / " + league;
    }

    /**
     * @param match Maç
     * @return Maç bu ligdense true
     */
    public boolean contains(MatchSummary match) {
        return country.equalsIgnoreCase(match.country()) && league.equalsIgnoreCase(match.league());
    }
}
