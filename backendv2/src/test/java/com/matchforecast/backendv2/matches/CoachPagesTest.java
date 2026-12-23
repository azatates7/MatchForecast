package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.util.List;
import java.util.stream.Stream;

import com.matchforecast.backendv2.matches.CoachPages.Entry;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import tools.jackson.databind.json.JsonMapper;

/**
 * Türkiye liglerinin teknik direktörleri Transfermarkt'ın lig sayfalarından (v1'deki CoachPagesTests ile aynı örnekler).
 */
class CoachPagesTest {

    private static final LocalDate TODAY = LocalDate.of(2026, 12, 23);

    private static String club(String name) {
        return "<a title=\"%s\" href=\"/x/startseite/verein/1\"><img src=\"i.png\" title=\"%s\" /></a>".formatted(name, name);
    }

    private static String row(String coach, String club, String tenure, String former) {
        return """
            <tr class="odd">
            <td><table class=inline-table><tr><td rowspan=2><a href="#"><img title="x" /></a></td><td class=hauptlink><a title="x" id="7" href="/x/profil/trainer/7">%s</a></td></tr><tr><td>53 yaşında</td></tr></table></td>
            <td>%s</td><td>%s</td><td class="rechts">%s </td></tr>
            """.formatted(coach, club(club), former == null ? "" : club(former), tenure);
    }

    // Sayfanın sonundaki kulüp bağlantıları son satıra karışmamalı.
    private static final String PAGE = "<h2> Güncel teknik direktörler </h2><table><tbody>"
        + row("&#220;mit &#214;zat", "Erzincanspor", "07 gün", null) + row("Okan Buruk", "Galatasaray SK", "04 yıl 05 ay 22 gün", null)
        + "</tbody></table><h2> Görevinden alınan teknik direktörler </h2><table><tbody>"
        + row("Eski Hoca", "Kulüpsüz", "03 ay 18 gün", "Erzincanspor") + row("Giden Hoca", "Kulüpsüz", "02 ay 21 gün", "Hatayspor")
        + "</tbody></table>" + club("Elazığspor") + club("Elazığspor");

    @Test
    void readsCoachClubAndStartDayAndMarksClubsWithoutCoach() {
        assertThat(CoachPages.parse(PAGE, TODAY)).containsExactly(
            new Entry("Erzincanspor", "Ümit Özat", LocalDate.of(2026, 12, 16), 7, TODAY),
            new Entry("Galatasaray SK", "Okan Buruk", LocalDate.of(2022, 7, 1), 7, TODAY),
            new Entry("Hatayspor", null, TODAY, null, TODAY));
        assertThat(CoachPages.parse("<html>bakım</html>", TODAY)).isEmpty();
        assertThat(CoachPages.parse(null, TODAY)).isEmpty();
    }

    @ParameterizedTest
    @CsvSource({"Besiktas,Turkey,Beşiktaş JK", "Rizespor,Turkey,Çaykur Rizespor", "Başakşehir,Turkey,İstanbul Başakşehir FK", "Istanbulspor,Turkey,İstanbulspor",
        "Bodrumspor,Turkey,Bodrum FK", "24 Erzincanspor,Turkey,Erzincanspor", "Konyaspor,Turkey,Konyaspor", "1922 Konyaspor,Turkey,", "Beşiktaş U19,Turkey,",
        "Adanaspor,Turkey,", "Beşiktaş,World,Beşiktaş JK", "Rizespor,World,"})
    void matchesClubNamesStrictly(String team, String country, String expected) {
        List<Entry> entries = Stream.of("Beşiktaş JK", "Çaykur Rizespor", "İstanbul Başakşehir FK", "İstanbulspor", "Bodrum FK", "Erzincanspor", "Konyaspor", "Adana Demirspor")
            .map(name -> new Entry(name, "Hoca", LocalDate.of(2026, 1, 1), 1, TODAY)).toList();

        Entry found = CoachPages.find(entries, team, country, TODAY);

        assertThat(found == null ? null : found.club()).isEqualTo(expected);
    }

    private static Entry at(String coach, int month, int day) {
        return new Entry("Takım", coach, LocalDate.of(2027, month, day), 1, LocalDate.of(2027, month, day));
    }

    // Hoca ayrılınca ad boş, yenisi gelince yeni ad; eski maçlar kendi hocasını gösterir.
    @Test
    void keepsEarlierCoachesAndUsesTheOneOfTheMatchDay() {
        List<Entry> entries = List.of();
        for (Entry read : List.of(at("Birinci", 1, 1), at("Birinci", 1, 31), at(null, 2, 1), at("İkinci", 2, 5))) {
            entries = CoachPages.merge(entries, List.of(read));
        }

        assertThat(entries).hasSize(3);
        assertThat(CoachPages.find(entries, "Takım", "Turkey", LocalDate.of(2026, 12, 31))).isNull();
        assertThat(CoachPages.find(entries, "Takım", "Turkey", LocalDate.of(2027, 1, 20)).coach()).isEqualTo("Birinci");
        assertThat(CoachPages.find(entries, "Takım", "Turkey", LocalDate.of(2027, 2, 3))).isNotNull().extracting(Entry::coach).isNull();
        assertThat(CoachPages.find(entries, "Takım", "Turkey", LocalDate.of(2027, 2, 10)).coach()).isEqualTo("İkinci");
        // 14 gündür sayfada görülmedi.
        assertThat(CoachPages.find(entries, "Takım", "Turkey", LocalDate.of(2027, 3, 1))).isNull();
    }

    @Test
    void sharesTheStoredFormatWithV1() {
        JsonMapper json = JsonMapper.builder().build();
        String v1 = "[{\"Club\":\"Hatayspor\",\"Coach\":null,\"Since\":\"2026-12-23\",\"TransfermarktId\":null,\"Seen\":\"2026-12-23\"}]";

        Entry[] entries = json.readValue(v1, Entry[].class);

        assertThat(entries).containsExactly(new Entry("Hatayspor", null, TODAY, null, TODAY));
        assertThat(json.readTree(json.writeValueAsString(entries))).isEqualTo(json.readTree(v1));
    }
}
