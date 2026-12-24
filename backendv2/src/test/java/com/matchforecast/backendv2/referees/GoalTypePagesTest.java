package com.matchforecast.backendv2.referees;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.List;

import com.matchforecast.backendv2.models.common.forecast.MatchInsights.GoalTypes;
import org.junit.jupiter.api.Test;

/**
 * Lig gollerinin türü TFF'nin sayfalarından okunur (v1'deki GoalTypePagesTests).
 */
class GoalTypePagesTest {

    private static final String SEASON = """
        <td class="x"><a href="/Default.aspx?pageID=28&kulupId=3590">BEŞİKTAŞ A.Ş.</a></td>
        <td nowrap="nowrap"><a href="/Default.aspx?pageID=29&macId=1">3 - 0</a></td>
        <td align="Right"><a href="/Default.aspx?pageID=28&kulupId=4123">ERZURUMSPOR FK</a></td>
        <td class="x"><a href="/Default.aspx?pageID=28&kulupId=4123">ERZURUMSPOR FK</a></td>
        <td nowrap="nowrap"><a href="/Default.aspx?pageID=29&macId=2">-</a></td>
        <td align="Right"><a href="/Default.aspx?pageID=28&kulupId=3590">BEŞİKTAŞ A.Ş.</a></td>
        """;

    private static final String MATCH = """
        <span id="c_grdTakim1_rptGoller_ctl00_Label3">Goller</span><a id="c_grdTakim1_rptGoller_ctl01_lblGol" href="#">EMİRHAN TOPÇU,21.dk (H)</a>
        <a id="c_grdTakim1_rptGoller_ctl02_lblGol" href="#">LEANDRO TROSSARD,27.dk (F)</a><a id="c_grdTakim2_rptGoller_ctl01_lblGol" href="#">A,90+3.dk (K)</a>
        <span id="c_tGolTipleri_ctl01_lblGolTipi">H:H - Kafa</span>
        """;

    @Test
    void readsPlayedMatchesOnly() {
        assertThat(GoalTypePages.parseMatches(SEASON)).containsExactly(new GoalTypePages.Played(1, "BEŞİKTAŞ A.Ş.", "ERZURUMSPOR FK", 3, 0));
        assertThat(GoalTypePages.parseMatches("<html>bakım</html>")).isEmpty();
    }

    @Test
    void readsGoalCodesOfBothTeams() {
        assertThat(GoalTypePages.parseCodes(MATCH)).isEqualTo(new GoalTypePages.Codes("HF", "K"));
    }

    // Sayfadaki K, golü yiyen takımın altındadır: 3-0'ın bir golü rakipten.
    @Test
    void countsOwnGoalsForTheOpponent() {
        assertThat(GoalTypePages.fitsScore(new GoalTypePages.Codes("HF", "K"), new GoalTypePages.Played(1, "A", "B", 3, 0))).isTrue();
        assertThat(GoalTypePages.fitsScore(new GoalTypePages.Codes("HF", "K"), new GoalTypePages.Played(1, "A", "B", 2, 1))).isFalse();
    }

    @Test
    void findsTheClubAndCounts() {
        List<GoalTypePages.Played> matches = GoalTypePages.parseMatches(SEASON);

        assertThat(GoalTypePages.clubName(matches, "Beşiktaş")).isEqualTo("BEŞİKTAŞ A.Ş.");
        assertThat(GoalTypePages.clubName(matches, "Eskişehirspor")).isNull();
        assertThat(GoalTypePages.count(List.of("HF", "", "PFK"))).isEqualTo(new GoalTypes(3, 2, 1, 1));
        assertThat(GoalTypePages.count(List.of("HF", "F"))).isNull();
    }
}
