package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.match.TeamRecentForm;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import org.junit.jupiter.api.Test;

/**
 * "Son 5 maç" tablosu: maçın kendisi ve sonrası sayılmaz; yolculuk türü takımın şehrine göre.
 */
class RecentFormsTest {

    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-21T19:00:00+03:00");

    private static TeamRecentMatch match(int daysBefore, Boolean isHome, String city) {
        return new TeamRecentMatch(KICKOFF.minusDays(daysBefore), "Süper Lig", "W", 100 + daysBefore, "Rakip", isHome, 2, 1, city, null);
    }

    @Test
    void onlyMatchesBeforeThisOneAreListedNewestFirst() {
        List<TeamRecentMatch> recent = List.of(match(0, true, "Istanbul"), match(20, true, "Istanbul"), match(3, false, "Ankara"),
            match(10, false, "Izmir"), match(7, true, "Istanbul"), match(14, false, "Istanbul"), match(30, false, "Trabzon"));

        TeamRecentForm form = RecentForms.before("Galatasaray", recent, KICKOFF);

        assertThat(form.last()).extracting(TeamRecentMatch::fixtureId).containsExactly(103, 107, 110, 114, 120);
    }

    @Test
    void travelUsesTheMostCommonHomeCity() {
        List<TeamRecentMatch> all = List.of(match(20, true, "Istanbul"), match(7, true, "istanbul"), match(5, true, "Kocaeli"),
            match(3, false, "Ankara"), match(10, false, "İzmit"), match(14, false, "ISTANBUL"), match(30, false, "Nowhere"), match(40, null, "Ankara"));
        TeamRecentForm form = new TeamRecentForm("Galatasaray", all);

        TeamRecentForm withTravel = RecentForms.withTravel(form, all, null, (from, to) -> switch (to) {
            case "Ankara" -> Double.valueOf(350);
            case "İzmit" -> Double.valueOf(90);
            default -> null;
        });

        assertThat(withTravel.last()).extracting(TeamRecentMatch::travel)
            .containsExactly("home", "home", "home", "plane", "bus", "bus", null, null);
        assertThat(RecentForms.homeCity(all)).isEqualTo("Istanbul");
    }
}