package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.match.MatchCoaches;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Teknik direktör kuralları: v1'deki CoachLineups ve ParseCoachRecord.
 */
class CoachesTest {

    private final JsonMapper json = JsonMapper.builder().build();

    private static final MatchSummary MATCH = new MatchSummary(9, OffsetDateTime.parse("2026-12-21T19:00:00+03:00"), "Süper Lig", "Turkey",
        "Galatasaray", "Fenerbahçe", "NS", null, null, null, null, null, 645, 611, null, null, null, null, null, 203, 2026, null);

    @Test
    void recordPicksTheOpenStintWithTheLatestStart() {
        String body = """
            {"errors":[],"response":[
              {"name":"F. Terim","firstname":"Fatih","career":[{"team":{"id":645},"start":"2017-12-01","end":"2022-01-10"}]},
              {"name":"O. Buruk","firstname":"Okan","career":[{"team":{"id":645},"start":"2022-06-01","end":null},{"team":{"id":1},"start":"2020-01-01","end":"2022-05-01"}]},
              {"name":"Caretaker","firstname":null,"career":[{"team":{"id":645},"start":"2022-05-20","end":null}]}
            ]}
            """;

        Coaches.CoachRecord record = Coaches.parseRecord(json.readValue(body, Coaches.CoachsResponse.class), 645);

        assertThat(record.current()).isEqualTo("Okan Buruk");
        assertThat(record.currentSince()).isEqualTo(LocalDate.of(2022, 6, 1));
        assertThat(record.former()).containsExactly("Fatih Terim");
    }

    @Test
    void lineupCoachesAndNameRules() {
        List<TeamLineup> lineups = List.of(new TeamLineup("galatasaray", null, List.of(), TeamLineup.OFFICIAL, " O. Buruk "),
            new TeamLineup("Fenerbahçe SK", null, List.of(), TeamLineup.OFFICIAL, "D. Tedesco"));

        MatchCoaches coaches = Coaches.fromLineups(MATCH, lineups);
        assertThat(coaches).isEqualTo(new MatchCoaches("O. Buruk", "D. Tedesco"));
        assertThat(Coaches.forTeam(lineups, "Fenerbahçe")).isNull();

        assertThat(Coaches.prefer("O. Buruk", "Okan Buruk")).isEqualTo("Okan Buruk");
        assertThat(Coaches.prefer("O. Buruk", "Fatih Terim")).isEqualTo("O. Buruk");
        assertThat(Coaches.prefer(null, "Fatih Terim")).isEqualTo("Fatih Terim");
        assertThat(Coaches.samePerson("G. van Bronckhorst", "Giovanni van Bronckhorst")).isTrue();
        assertThat(Coaches.isAbbreviated("O. Buruk")).isTrue();
        assertThat(Coaches.isAbbreviated("Okan Buruk")).isFalse();
    }

    @Test
    void leaguePageComesBeforeTheOutdatedRecordButNotBeforeTheMatchLineup() {
        MatchDataProvider data = mock(MatchDataProvider.class);
        CoachPages pages = mock(CoachPages.class);
        LocalDate day = LocalDate.of(2026, 12, 1);
        when(data.coachRecord(645)).thenReturn(new Coaches.CoachRecord("Fatih Terim", day, List.of()));
        when(pages.find(MATCH, "Galatasaray")).thenReturn(new CoachPages.Entry("Galatasaray SK", "Okan Buruk", day, 1, day));
        when(pages.find(MATCH, "Fenerbahçe")).thenReturn(new CoachPages.Entry("Fenerbahçe SK", null, day, null, day));
        Coaches coaches = new Coaches(data, pages);

        // Görevi boşalan takımda eski hoca gösterilmez.
        assertThat(coaches.resolve(MATCH, List.of())).isEqualTo(new MatchCoaches("Okan Buruk", null));
        assertThat(coaches.record(MATCH, "Galatasaray", 645).current()).isEqualTo("Okan Buruk");
        // Maçın resmi 11'i önce gelir; kısaltması lig sayfasındaki adla açılır.
        assertThat(coaches.resolve(MATCH, List.of(new TeamLineup("Galatasaray", null, List.of(), TeamLineup.OFFICIAL, "O. Buruk"),
            new TeamLineup("Fenerbahçe", null, List.of(), TeamLineup.OFFICIAL, "Vekil Hoca")))).isEqualTo(new MatchCoaches("Okan Buruk", "Vekil Hoca"));
    }
}
