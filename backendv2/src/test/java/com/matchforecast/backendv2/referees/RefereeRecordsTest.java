package com.matchforecast.backendv2.referees;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.mock;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.forecasts.SquadValues;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.RefereeCategoryStats;
import com.matchforecast.backendv2.models.common.match.RefereeRecord;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.matchforecast.backendv2.referees.RefereeRecords.FixtureDiscipline;
import com.matchforecast.backendv2.referees.RefereeRecords.RefereeFixture;
import com.matchforecast.backendv2.referees.TeamStrength.Tier;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Hakem özeti ve takım gücü: v1'deki RefereeRecordBuilder ve TeamStrength kuralları.
 */
class RefereeRecordsTest {

    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-21T19:00:00+03:00");
    private final JsonMapper json = JsonMapper.builder().build();
    private final TeamStrength strength = new TeamStrength(json, new SquadValues(json));
    private final RefereeRecords records = new RefereeRecords(mock(MatchDataProvider.class), strength);

    private static final LeagueStandings STANDINGS = new LeagueStandings("Süper Lig", null, List.of(
        row(1, 645, "Galatasaray", 40, "Champions League"),
        row(2, 10, "Samsunspor", 35, "Champions League Qualification"),
        row(3, 11, "Kayserispor", 20, null),
        row(17, 12, "Bodrum FK", 12, null),
        row(18, 13, "Adana Demirspor", 10, "Relegation")), false);

    private static MatchSummary match(String home, int homeId, String away, int awayId) {
        return new MatchSummary(9, KICKOFF, "Süper Lig", "Turkey", home, away, "NS", null, null, "Ali Palabıyık", null, null, homeId, awayId, null, null,
            null, null, null, 203, 2026, null);
    }

    private static StandingRow row(int rank, int teamId, String team, int points, String description) {
        return new StandingRow(rank, teamId, team, null, 15, 0, 0, 0, 0, 0, 0, points, null, description, null, null, null, null, null, null);
    }

    @Test
    void refereeNamesMatchBySurnameAndInitial() {
        assertThat(RefereeRecords.sameReferee("Fatih Tokail", "F. Tokail")).isTrue();
        assertThat(RefereeRecords.sameReferee("Ali Palabıyık", "A. Palabiyik")).isTrue();
        assertThat(RefereeRecords.sameReferee("Halil Umut Meler", "H. Meler")).isTrue();
        assertThat(RefereeRecords.sameReferee("Ali Yilmaz", "B. Yilmaz")).isFalse();
        assertThat(RefereeRecords.refereeName("Ali Palabıyık, Turkey")).isEqualTo("Ali Palabıyık");
    }

    @Test
    void domesticTeamsAreClassifiedFromListAndTable() {
        var tierOf = strength.classifier(match("Galatasaray", 645, "Kayserispor", 11), STANDINGS);

        assertThat(tierOf.apply(645, "Galatasaray").level()).isEqualTo(Tier.STRONG);
        assertThat(tierOf.apply(10, "Samsunspor").level()).isEqualTo(Tier.STRONG);
        assertThat(tierOf.apply(11, "Kayserispor").level()).isEqualTo(Tier.AVERAGE);
        assertThat(tierOf.apply(12, "Bodrum FK").level()).isEqualTo(Tier.WEAK);
        assertThat(tierOf.apply(13, "Adana Demirspor").level()).isEqualTo(Tier.WEAK);
        assertThat(tierOf.apply(99, "Unknown")).isNull();
        assertThat(TeamStrength.sameTeam("Inter", "Inter Turku")).isFalse();
        assertThat(TeamStrength.sameTeam("AZ Alkmaar", "AZ Alkmaar 1967")).isTrue();
    }

    @Test
    void summaryGroupsMatchesByCategoryFromTheStrongerTeamsView() {
        List<RefereeFixture> fixtures = List.of(
            new RefereeFixture(1, KICKOFF.minusDays(7), "A. Palabiyik", 645, "Galatasaray", 12, "Bodrum FK", 3, 0),
            new RefereeFixture(2, KICKOFF.minusDays(14), "A. Palabiyik", 12, "Bodrum FK", 645, "Galatasaray", 1, 1),
            new RefereeFixture(3, KICKOFF.minusDays(21), "A. Palabiyik", 11, "Kayserispor", 13, "Adana Demirspor", 0, 2));
        List<FixtureDiscipline> discipline = List.of(new FixtureDiscipline(1, 1, 3, 0, 1, 1, 0), new FixtureDiscipline(2, 4, 2, 0, 0, 0, 1));

        RefereeRecord record = records.build(match("Galatasaray", 645, "Kayserispor", 11), "Ali Palabıyık", fixtures, discipline, STANDINGS);

        assertThat(record.matchCategory()).isEqualTo(RefereeRecords.STRONG_VS_AVERAGE);
        assertThat(record.categories()).extracting(RefereeCategoryStats::category).containsExactly("All", "StrongVsWeak", "AverageVsWeak");
        RefereeCategoryStats strongVsWeak = record.categories().get(1);
        assertThat(strongVsWeak.matches()).isEqualTo(2);
        assertThat(strongVsWeak.strongerWins()).isEqualTo(1);
        assertThat(strongVsWeak.strongerDraws()).isEqualTo(1);
        // Galatasaray (üst takım): 1. maçta 1 sarı, 2. maçta 2 sarı; Bodrum: 3 ve 4.
        assertThat(strongVsWeak.strongerYellowPerMatch()).isEqualTo(1.5);
        assertThat(strongVsWeak.weakerYellowPerMatch()).isEqualTo(3.5);
        assertThat(strongVsWeak.strongerPenalties()).isEqualTo(2);
        assertThat(strongVsWeak.weakerPenalties()).isZero();
        RefereeCategoryStats all = record.categories().get(0);
        assertThat(all.goalsPerMatch()).isEqualTo(2.33);
        assertThat(all.homeWins()).isEqualTo(1);
        assertThat(all.homeLosses()).isEqualTo(1);
        assertThat(all.yellowPerMatch()).isEqualTo(5.0);
        // Kart verisi yalnızca iki maçta: üçüncü maç kart ortalamasına girmez.
        assertThat(record.categories().get(2).yellowPerMatch()).isNull();
    }
}