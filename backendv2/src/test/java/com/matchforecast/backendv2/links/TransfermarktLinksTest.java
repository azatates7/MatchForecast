package com.matchforecast.backendv2.links;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.List;
import java.util.stream.Stream;

import com.matchforecast.backendv2.links.TransfermarktLinks.Candidate;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;

/**
 * Transfermarkt adresleri ve ad eşleştirmesi (v1'deki TransfermarktLinksTests ile aynı örnekler).
 */
class TransfermarktLinksTest {

    @ParameterizedTest
    @CsvSource(delimiter = '|', nullValues = "NULL", value = {
        "Barış Alper Yılmaz|baris-alper-yilmaz",
        "Aurèle Amenda|aurele-amenda",
        "Brighton & Hove Albion|brighton-hove-albion",
        "'  '|-",
        "NULL|-"})
    void slugIsAsciiLowercaseWithHyphens(String name, String expected) {
        assertThat(TransfermarktLinks.slug(name)).isEqualTo(expected);
    }

    @Test
    void profileAndSearchUrlsUseLanguageHost() {
        assertThat(TransfermarktLinks.profileUrl(TransfermarktLinks.PLAYER, 68863, "Mauro Icardi", "tr"))
            .isEqualTo("https://www.transfermarkt.com.tr/mauro-icardi/profil/spieler/68863");
        assertThat(TransfermarktLinks.profileUrl(TransfermarktLinks.TEAM, 141, "Galatasaray", "en-US"))
            .isEqualTo("https://www.transfermarkt.com/galatasaray/startseite/verein/141");
        assertThat(TransfermarktLinks.searchUrl("Leif Davis", null))
            .isEqualTo("https://www.transfermarkt.com.tr/schnellsuche/ergebnis/schnellsuche?query=Leif%20Davis");
        assertThat(TransfermarktLinks.searchUrl("Çağlar Söyüncü & co", null)).endsWith("?query=%C3%87a%C4%9Flar%20S%C3%B6y%C3%BCnc%C3%BC%20%26%20co");
    }

    @Test
    void nameKeysAddGermanSpellingWhenDifferent() {
        assertThat(TransfermarktLinks.nameKeys("Bayern München")).containsExactly("bayern munchen", "bayern muenchen");
        assertThat(TransfermarktLinks.nameKeys("Borussia Mönchengladbach")).containsExactly("borussia monchengladbach", "borussia moenchengladbach");
        assertThat(TransfermarktLinks.nameKeys("Galatasaray")).containsExactly("galatasaray");
    }

    @ParameterizedTest
    @CsvSource(delimiter = '|', value = {"Beşiktaş JK|besiktas", "1. FC Köln|koln", "Paris Saint-Germain|paris saint germain", "FC Barcelona|barcelona"})
    void nameKeyDropsAccentsAndClubAffixes(String name, String expected) {
        assertThat(TransfermarktLinks.nameKey(name)).isEqualTo(expected);
    }

    @ParameterizedTest
    @CsvSource(delimiter = '|', nullValues = "NULL", value = {"Coventry|990", "Ipswich|677", "Konyaspor|2293", "Inter|46", "Xy|NULL", "Unknown FC|NULL"})
    void pickTeamPrefersExactThenPrefixSkipsNonFirstTeamsLowestId(String apiName, Integer expected) {
        List<Candidate> candidates = Stream.of(
                new Object[] {"Coventry City", 990}, new Object[] {"Coventry City Women", 40}, new Object[] {"Coventry United", 61000},
                new Object[] {"Ipswich Town", 677}, new Object[] {"Ipswich Town U21", 30},
                new Object[] {"Konyaspor", 2293}, new Object[] {"Konyaspor U19", 15}, new Object[] {"Konyaspor Kadın", 10},
                new Object[] {"Inter Milan", 46}, new Object[] {"Inter Turku", 3400}, new Object[] {"Inter Miami CF", 69261})
            .map(c -> new Candidate(TransfermarktLinks.nameKey((String) c[0]), (Integer) c[1]))
            .toList();

        assertThat(TransfermarktLinks.pickTeam(candidates, TransfermarktLinks.nameKey(apiName))).isEqualTo(expected);
    }
}