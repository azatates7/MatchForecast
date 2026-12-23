package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.OutcomeProbabilities;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;

/**
 * Maçın ortamı ve kadronun beklentiye etkisi (v1'deki MatchSettingTests ile aynı örnekler).
 */
class MatchSettingTest {

    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-20T19:00:00Z");

    private static MatchSummary match(String round, int league, String venue, String city) {
        return new MatchSummary(999, KICKOFF, "Kupa", "Turkey", "Ev", "Dep", "NS", null, null, null, null, null, 1, 2, null, null, venue, city, null,
            league, 2026, round);
    }

    private static MatchSummary match(String round, int league) {
        return match(round, league, null, null);
    }

    private static MatchSummary match() {
        return match("Regular Season - 16", 203);
    }

    private static TeamRecentMatch meeting(int daysAgo, int scored, int conceded, boolean isHome, int league) {
        return new TeamRecentMatch(KICKOFF.minusDays(daysAgo), "Kupa", scored > conceded ? "W" : scored < conceded ? "L" : "D", 0, "Dep", isHome, scored,
            conceded, "Istanbul", null, true, league, 2026, "Ev Stadı");
    }

    private static GoalBaseline baseline(String source, Double yellowCards) {
        return new GoalBaseline(1.5, 1.2, 1.5, 1.2, 100, source, null, null, false, 1.2, 10.0, yellowCards, false);
    }

    @ParameterizedTest
    @CsvSource({"Final,206,Yeni Stadyum,Konya,true", "Final,206,Ataturk Olimpiyat Stadi,Istanbul,true", "Final,206,Ev Stadı,Istanbul,false",
        "Final,206,İlçe Stadı,İstanbul,false", "Final,551,,,true", "Final,529,,,false", "Final,206,,,false",
        "Regular Season - 16,203,Yeni Stadyum,Konya,false"})
    void neutralOnlyWhenVenueIsNotTheHomeTeams(String round, int league, String venue, String city, boolean expected) {
        assertThat(VenueEffect.isNeutral(match(round, league, venue, city), List.of(meeting(10, 1, 0, true, 203)))).isEqualTo(expected);
    }

    @Test
    void homeAdvantageIsRemovedOrReduced() {
        GoalBaseline baseline = baseline(GoalBaseline.SEASON, null);

        GoalBaseline neutral = baseline.withHomeAdvantage(0, "tarafsız");
        GoalBaseline closed = baseline.withHomeAdvantage(VenueEffect.CLOSED_DOORS_SHARE, "seyircisiz");

        assertThat(neutral.home()).isEqualTo(1.34);
        assertThat(neutral.away()).isEqualTo(1.34);
        assertThat(neutral.firstHalf()).isEqualTo(1.19);
        assertThat(closed.home()).isBetween(1.39, 1.49);
        assertThat(neutral.adjustments()).containsExactly("tarafsız");
        assertThat(neutral.absencesApplied()).isFalse();
        assertThat(baseline.withHomeAdvantage(1, "x")).isSameAs(baseline);
    }

    @Test
    void headToHeadUsesLastFiveLeagueMeetingsBeforeTheMatch() {
        // Averaj 2 + 2 + 1 = 5, maç sayısı + 2 = 5: üs 1 × 0,04.
        List<TeamRecentMatch> meetings = List.of(meeting(100, 2, 0, true, 203), meeting(200, 3, 1, false, 203), meeting(300, 1, 0, true, 203),
            meeting(400, 0, 9, true, 206), meeting(-1, 0, 9, true, 203));
        double factor = HeadToHead.factor(meetings, match(), 0.04);

        assertThat(factor).isCloseTo(Math.exp(0.04), within(1e-9));
        assertThat(HeadToHead.factor(List.of(), match(), 0.04)).isEqualTo(1);
        assertThat(HeadToHead.factor(meetings, match(), 0)).isEqualTo(1);

        GoalBaseline season = baseline(GoalBaseline.SEASON, null).withHeadToHead(factor);
        assertThat(season.home()).isEqualTo(1.56);
        assertThat(season.away()).isEqualTo(1.15);
        // Kupa ve puan durumu hesabında uygulanmaz.
        assertThat(baseline(GoalBaseline.CUP, null).withHeadToHead(factor).home()).isEqualTo(1.5);
    }

    @Test
    void derbyRaisesOnlyYellowCards() {
        assertThat(Derbies.isDerby(645, 611)).isTrue();
        assertThat(Derbies.isDerby(611, 645)).isTrue();
        assertThat(Derbies.isDerby(645, 1)).isFalse();
        assertThat(Derbies.isDerby(null, 611)).isFalse();

        GoalBaseline derby = baseline(GoalBaseline.SEASON, 4.0).withDerby(0.25);
        assertThat(derby.yellowCards()).isEqualTo(5.0);
        assertThat(derby.corners()).isEqualTo(10.0);
        assertThat(derby.home()).isEqualTo(1.5);
        assertThat(baseline(GoalBaseline.SEASON, null).withDerby(0.25).adjustments()).isEmpty();
    }

    @Test
    void notesDescribeTheSetting() {
        MatchNotes.Side side = new MatchNotes.Side("Ev", List.of(), List.of(), null);

        List<String> notes = MatchNotes.build(match(), side, side, List.of(), null,
            new MatchNotes.Setting(true, true, true, List.of(meeting(200, 1, 1, false, 203), meeting(100, 2, 1, true, 203))));

        assertThat(notes).containsExactly("Derbi: iki takım arasında büyük rekabet var.", "Tarafsız saha: ev sahibi avantajı yok.",
            "Seyircisiz maç: ev sahibi avantajı azalır.",
            "Aradaki son 2 maç (Ev açısından, en yeni önce): G 2-1 (iç saha, 2026), B 1-1 (deplasman, 2026).");
    }

    // 11 oyuncu 10'ar maçın hepsinde başladı; 12 numara yedek golcü, 13 numara yedek kaleci.
    private static List<PlayerSeasonStats> squad() {
        List<PlayerSeasonStats> squad = new ArrayList<>(IntStream.rangeClosed(1, 11)
            .mapToObj(i -> new PlayerSeasonStats(i, "P" + i, 10, 10, 900, i == 11 ? 6 : 0, 0, 7.0, 0, 0, 0)).toList());
        squad.add(new PlayerSeasonStats(12, "Yedek", 10, 0, 200, 4, 0, 7.0, 0, 0, 0));
        squad.add(new PlayerSeasonStats(13, "Yedek kaleci", 0, 0, 0, 0, 0, null, 0, 0, 0));

        return squad;
    }

    private static TeamLineup lineup(String kind, int... ids) {
        return new TeamLineup("Ev", "4-3-3", IntStream.of(ids)
            .mapToObj(i -> new LineupPlayer("P" + i, null, i == 1 || i == 13 ? "Goalkeeper" : "Attacker", i, null)).toList(), kind, null);
    }

    @Test
    void lineupComparesTodayWithTheUsualEleven() {
        TeamLineup usual = lineup(TeamLineup.OFFICIAL, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
        // Golcü (payı 0,6) yok, yedeği (payı 0,4) var: 1 + 0,2 × (0,4 - 0,6)
        assertThat(LineupStrength.factor(lineup(TeamLineup.OFFICIAL, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12), squad(), 0.2)).isCloseTo(0.96, within(1e-6));
        assertThat(LineupStrength.factor(usual, squad(), 0.2)).isCloseTo(1, within(1e-6));
        assertThat(LineupStrength.factor(lineup(TeamLineup.PROBABLE, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11), squad(), 0.2)).isNull();
        assertThat(LineupStrength.factor(null, squad(), 0.2)).isNull();

        assertThat(LineupStrength.keeperRested(lineup(TeamLineup.OFFICIAL, 13, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11), squad())).isTrue();
        assertThat(LineupStrength.keeperRested(usual, squad())).isFalse();
        assertThat(LineupStrength.keeperRested(null, squad())).isNull();
    }

    private static TeamAbsence missing(String position, double minutes, String status) {
        return new TeamAbsence("Ev", position, status, null, null, position, null, null, null, minutes);
    }

    private static double opponent(String team, Boolean keeperRested, TeamAbsence... players) {
        return AbsenceImpact.opponentFactor(List.of(players), team, 0.05, 0.1, keeperRested);
    }

    @Test
    void keeperAndDefenceAbsencesRaiseTheOpponentsGoals() {
        TeamAbsence keeper = missing("Goalkeeper", 0.9, TeamAbsence.INJURED);
        TeamAbsence defender = missing("Defender", 1, TeamAbsence.INJURED);

        assertThat(opponent("Ev", null, keeper)).isCloseTo(1.05, within(1e-6));
        assertThat(opponent("Ev", null, missing("Goalkeeper", 0.1, TeamAbsence.INJURED))).isEqualTo(1);
        assertThat(opponent("Ev", null, defender, defender)).isCloseTo(1.05, within(1e-6));
        assertThat(opponent("Ev", null, missing("Defender", 1, TeamAbsence.DOUBTFUL))).isEqualTo(1);
        assertThat(opponent("Dep", null, keeper)).isEqualTo(1);
        // Resmi 11 biliniyorsa eksik listesine bakılmaz.
        assertThat(opponent("Ev", false, keeper)).isEqualTo(1);
        assertThat(opponent("Ev", true)).isCloseTo(1.05, within(1e-6));
    }

    @Test
    void qualificationOnlyInTheDecidingMatch() {
        assertThat(Qualification.decides(match("Quarter-finals", 206), null, List.of())).isTrue();
        assertThat(Qualification.decides(match("Final", 2), null, List.of())).isTrue();
        assertThat(Qualification.decides(match("Quarter-finals", 2), meeting(7, 1, 0, false, 2), List.of())).isTrue();
        assertThat(Qualification.decides(match("Quarter-finals", 2), null, List.of())).isFalse();
        assertThat(Qualification.decides(match("Semi-finals", 143), null, List.of())).isFalse();
        assertThat(Qualification.decides(match("3rd Place Final", 206), null, List.of())).isFalse();
        assertThat(Qualification.decides(match(), null, List.of())).isFalse();
        assertThat(Qualification.decides(match("Group A - 3", 206), null, List.of())).isFalse();
        // Rövanş fikstürde görünüyorsa bu ilk maçtır.
        assertThat(Qualification.decides(match("Quarter-finals", 206), null,
            List.of(new TeamNextMatch(KICKOFF.plusDays(7), "Kupa", 5, "Dep", false)))).isFalse();
        // Sonraki maçlar listesinde bu maçın kendisi rövanş sayılmaz.
        assertThat(Qualification.decides(match("Quarter-finals", 206), null, List.of(new TeamNextMatch(KICKOFF, "Kupa", 999, "Dep", true)))).isTrue();
    }

    @ParameterizedTest
    @CsvSource({"Round of 16,2,0,1,1.15,1", "3rd Qualifying Round,848,3,1,1,1.15", "Play-offs,3,1,1,1,1", "Final,2,0,1,1,1",
        "League Stage - 4,2,0,1,1,1", "Semi-finals,143,0,1,1,1"})
    void secondLegRaisesTheTrailingTeamOnlyInUefaTies(String round, int league, int scored, int conceded, double home, double away) {
        TeamRecentMatch firstLeg = meeting(7, scored, conceded, false, league);
        SecondLeg.Factors none = new SecondLeg.Factors(1, 1);

        assertThat(SecondLeg.factors(match(round, league), firstLeg, List.of(new TeamNextMatch(KICKOFF, "Kupa", 999, "Dep", true)), 0.15))
            .isEqualTo(new SecondLeg.Factors(home, away));
        // Rövanşı daha oynanacaksa bu maç ilk maçtır (bulunan önceki maç lig aşamasındandır).
        assertThat(SecondLeg.factors(match(round, league), firstLeg, List.of(new TeamNextMatch(KICKOFF.plusDays(7), "Kupa", 5, "Dep", false)), 0.15))
            .isEqualTo(none);
        assertThat(SecondLeg.factors(match(round, league), null, List.of(), 0.15)).isEqualTo(none);
    }

    @Test
    void secondLegIsWrittenToTheAdjustments() {
        GoalBaseline baseline = baseline(GoalBaseline.CUP, null);
        GoalBaseline changed = baseline.withSecondLeg(1.15, 1);

        assertThat(changed.home()).isEqualTo(1.72);
        assertThat(changed.away()).isEqualTo(1.2);
        assertThat(changed.adjustments()).containsExactly("rövanş: ilk maçın skoru dahil");
        assertThat(baseline.withSecondLeg(1, 1)).isSameAs(baseline);
    }

    @Test
    void qualificationCountsExtraTimePenaltiesAndFirstLeg() {
        assertThat(Qualification.home(1.4, 1.4, -0.1, 0)).isCloseTo(0.5, within(1e-6));
        assertThat(Qualification.home(1.8, 1.0, -0.1, 0)).isBetween(0.65, 0.75);
        assertThat(Qualification.home(1.8, 1.0, -0.1, 2)).isGreaterThan(0.9);
        assertThat(Qualification.home(1.8, 1.0, -0.1, -2)).isLessThan(0.3);

        OutcomeProbabilities outcomes = Qualification.apply(new OutcomeProbabilities(50, 25, 25, 50, null, null, null, null, null, null), 0.999);
        assertThat(outcomes.qualifyHome()).isEqualTo(99);
        assertThat(outcomes.qualifyAway()).isEqualTo(1);
    }

    @Test
    void leagueStrengthKnowsLowerLeagues() {
        assertThat(LeagueStrength.offset(204)).isEqualTo(-515);
        assertThat(LeagueStrength.offset(205)).isLessThan(LeagueStrength.offset(204)).isGreaterThan(LeagueStrength.offset(552));
        assertThat(LeagueStrength.offset(9999)).isNull();
    }
}
