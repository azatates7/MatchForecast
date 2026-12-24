package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.AbsenceImpact;
import com.matchforecast.backendv2.forecasts.engine.EngineSamples;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiMetric;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.forecasts.engine.ForecastPrompt;
import com.matchforecast.backendv2.forecasts.engine.GoalBaseline;
import com.matchforecast.backendv2.forecasts.engine.MatchNotes;
import com.matchforecast.backendv2.forecasts.engine.SeasonRatings;
import com.matchforecast.backendv2.matches.Coaches.CoachRecord;
import com.matchforecast.backendv2.matches.FixtureStats;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.referees.RefereeRecords.RefereeFixture;
import org.junit.jupiter.api.Test;

/**
 * Sezon verisinden beklenti, Elo, eksik oyuncu payı ve küçük etkiler (v1'deki SeasonRatingsTests ile aynı örnekler).
 */
class SeasonRatingsTest {

    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-20T19:00:00+03:00");
    private static final ForecastProperties OPTIONS = EngineSamples.options(5, 55, 92);

    private static MatchSummary match(String round, int league, int away) {
        return new MatchSummary(900, KICKOFF, "Lig", "Turkey", "Ev", "Dep", "NS", null, null, null, null, null, 1, away, null, null, null, null, null,
            league, 2026, round);
    }

    private static MatchSummary match() {
        return match("Regular Season - 17", 203, 2);
    }

    private static RefereeFixture game(int id, int daysAgo, int home, int away, int homeGoals, int awayGoals) {
        return new RefereeFixture(id, KICKOFF.minusDays(daysAgo), null, home, "T" + home, away, "T" + away, homeGoals, awayGoals,
            homeGoals > 0 ? 1 : 0, 0);
    }

    // Dört takımlı lig, herkes 1-1 berabere: güçler eşit.
    private static List<RefereeFixture> level() {
        return IntStream.range(0, 24).mapToObj(i -> game(i + 1, 200 - i * 7, i % 4 + 1, (i + 1 + i / 4 % 3) % 4 + 1, 1, 1)).toList();
    }

    private static List<RefereeFixture> levelAnd(RefereeFixture... games) {
        List<RefereeFixture> all = new ArrayList<>(level());
        all.addAll(List.of(games));

        return all;
    }

    private static GoalBaseline league(List<RefereeFixture> games, Map<Integer, FixtureStats> stats) {
        return SeasonRatings.forLeague(match(), games, List.of(), stats, OPTIONS);
    }

    @Test
    void yellowCardsFollowTheReferee() {
        // Hakem A'nın maçlarında 6, diğerlerinde 3 sarı kart; takımlar her iki grupta da oynar.
        List<RefereeFixture> games = level().stream()
            .map(g -> new RefereeFixture(g.fixtureId(), g.kickoff(), g.fixtureId() % 2 == 0 ? "Halil Umut Meler" : "B. Other", g.homeTeamId(), g.homeTeam(),
                g.awayTeamId(), g.awayTeam(), g.homeGoals(), g.awayGoals(), g.firstHalfHome(), g.firstHalfAway()))
            .toList();
        Map<Integer, FixtureStats> stats = new HashMap<>();
        games.forEach(g -> stats.put(g.fixtureId(), new FixtureStats(g.fixtureId(), null, null, 10, g.fixtureId() % 2 == 0 ? 6 : 3)));

        GoalBaseline strict = SeasonRatings.forLeague(match().withReferee("H. Meler", "Turkey"), games, List.of(), stats, OPTIONS);
        GoalBaseline lenient = SeasonRatings.forLeague(match().withReferee("B. Other", null), games, List.of(), stats, OPTIONS);
        GoalBaseline unknown = SeasonRatings.forLeague(match(), games, List.of(), stats, OPTIONS);
        GoalBaseline fresh = SeasonRatings.forLeague(match().withReferee("New Referee", null), games, List.of(), stats, OPTIONS);

        assertThat(strict.yellowCards()).isGreaterThan(unknown.yellowCards());
        assertThat(unknown.yellowCards()).isGreaterThan(lenient.yellowCards());
        assertThat(strict.adjustments()).containsExactly(GoalBaseline.REFEREE_INCLUDED);
        assertThat(fresh).isEqualTo(unknown);
        assertThat(unknown.adjustments()).isEmpty();
        assertThat(strict.home()).isEqualTo(unknown.home());
        assertThat(strict.corners()).isEqualTo(unknown.corners());
    }

    @Test
    void recentMatchesWeighMore() {
        // Takım 1 aynı iki sonucu alır (4-0 ve 0-0); yalnızca hangisinin yeni olduğu değişir.
        GoalBaseline hot = league(levelAnd(game(101, 190, 1, 3, 0, 0), game(102, 5, 1, 3, 4, 0)), Map.of());
        GoalBaseline cold = league(levelAnd(game(101, 190, 1, 3, 4, 0), game(102, 5, 1, 3, 0, 0)), Map.of());

        assertThat(hot.home()).isGreaterThan(cold.home());
        assertThat(hot.source()).isEqualTo(GoalBaseline.SEASON);
    }

    @Test
    void usesXgAndIgnoresMatchesAfterKickoff() {
        Map<Integer, FixtureStats> stats = new HashMap<>();
        level().forEach(g -> stats.put(g.fixtureId(),
            new FixtureStats(g.fixtureId(), g.homeTeamId() == 1 ? 3.0 : 1.0, g.awayTeamId() == 1 ? 3.0 : 1.0, 10, 4)));
        GoalBaseline plain = league(level(), Map.of());
        GoalBaseline withXg = league(level(), stats);

        assertThat(withXg.home()).isGreaterThan(plain.home());
        assertThat(withXg.usesXg()).isTrue();
        assertThat(plain.usesXg()).isFalse();
        assertThat(withXg.corners()).isEqualTo(10.0);
        assertThat(withXg.yellowCards()).isEqualTo(4.0);
        assertThat(plain.corners()).isNull();
        assertThat(league(levelAnd(game(500, -3, 1, 2, 9, 0)), Map.of())).isEqualTo(plain);
    }

    @Test
    void needsBothTeamsAndEnoughMatches() {
        assertThat(SeasonRatings.forLeague(match("Regular Season - 17", 203, 77), level(), List.of(), Map.of(), OPTIONS)).isNull();
        assertThat(league(level().subList(0, 19), Map.of())).isNull();
    }

    @Test
    void eloRewardsBeatingStrongerOpponentAndPullsBackBetweenSeasons() {
        Map<Integer, Double> before = SeasonRatings.elo(level(), List.of(), KICKOFF);
        Map<Integer, Double> after = SeasonRatings.elo(levelAnd(game(101, 5, 1, 2, 2, 0)), List.of(), KICKOFF);
        assertThat(after.get(1)).isGreaterThan(before.get(1));
        assertThat(after.get(2)).isLessThan(before.get(2));

        // Önceki sezonun farkı azalarak taşınır; yeni takım ortalamanın altında başlar.
        List<RefereeFixture> lastSeason = List.of(game(201, 400, 1, 2, 5, 0), game(202, 390, 1, 2, 5, 0));
        Map<Integer, Double> old = SeasonRatings.elo(lastSeason, List.of(), KICKOFF.minusDays(380));
        Map<Integer, Double> next = SeasonRatings.elo(List.of(game(203, 10, 9, 8, 0, 0)), lastSeason, KICKOFF);
        assertThat(next.get(1)).isBetween(1500.0, old.get(1));
        assertThat(next.get(9)).isLessThan(1500);
    }

    @Test
    void cupMatchComparesTeamsFromDifferentLeagues() {
        MatchDataProvider data = mock(MatchDataProvider.class);
        when(data.seasonFixtures(203, 2026)).thenReturn(List.of(game(1, 30, 1, 3, 1, 1)));
        when(data.seasonFixtures(204, 2026)).thenReturn(List.of(game(2, 30, 2, 4, 1, 1)));
        MatchSummary cup = match("Round of 32", 206, 2);

        GoalBaseline baseline = SeasonRatingsLoader.load(data, cup, List.of(leagueMatch(203)), List.of(leagueMatch(204)), OPTIONS);

        // Üst lig takımı alt lig takımına karşı belirgin favori.
        assertThat(baseline.source()).isEqualTo(GoalBaseline.CUP);
        assertThat(baseline.home()).isGreaterThan(2);
        assertThat(baseline.away()).isLessThan(1);
        // Ligi listede olmayan takım: hesap yok.
        assertThat(SeasonRatingsLoader.load(data, cup, List.of(leagueMatch(203)), List.of(leagueMatch(9999)), OPTIONS)).isNull();
    }

    @Test
    void cupMatchUsesLeagueDataOnlyForTeamsOfTheSameTopLeagueWithXg() {
        assertThat(sameLeagueCup(203, true).source()).isEqualTo(GoalBaseline.SEASON);
        assertThat(sameLeagueCup(203, true).corners()).isNull();
        assertThat(sameLeagueCup(203, true).yellowCards()).isNull();
        assertThat(sameLeagueCup(203, true).firstHalf()).isNull();
        assertThat(sameLeagueCup(203, false).source()).isEqualTo(GoalBaseline.CUP);
        assertThat(sameLeagueCup(204, true).source()).isEqualTo(GoalBaseline.CUP);
    }

    private static GoalBaseline sameLeagueCup(int league, boolean hasXg) {
        MatchDataProvider data = mock(MatchDataProvider.class);
        when(data.seasonFixtures(league, 2026)).thenReturn(level());
        when(data.seasonStats(league, 2026, level())).thenReturn(level().stream()
            .map(g -> new FixtureStats(g.fixtureId(), hasXg ? 1.2 : null, hasXg ? 1.0 : null, 10, 4)).toList());

        return SeasonRatingsLoader.load(data, match("Group Stage - 3", 206, 2), List.of(leagueMatch(league)), List.of(leagueMatch(league)), OPTIONS);
    }

    @Test
    void promptNamesEachTeamsOwnLeagueInCupMatches() {
        MatchSummary cup = match("Group Stage - 3", 206, 2);

        assertThat(ForecastPrompt.buildUser(cup, List.of(form("Ev", 203), form("Dep", 203)), List.of()))
            .contains("Takımların kendi ligi (bu sezon): Ev Lig; Dep Lig. Aynı ligdeler.");
        assertThat(ForecastPrompt.buildUser(cup, List.of(form("Ev", 203), form("Dep", 204)), List.of()))
            .contains("Takımların kendi ligi (bu sezon): Ev Lig; Dep Lig.").doesNotContain("Aynı ligdeler");
        assertThat(ForecastPrompt.buildUser(match(), List.of(form("Ev", 203), form("Dep", 203)), List.of())).doesNotContain("Takımların kendi ligi");
    }

    private static TeamForm form(String team, int leagueId) {
        return new TeamForm(team, null, null, null, null, null, null, null, null, List.of(leagueMatch(leagueId)), null, null, null, null, null, null, null);
    }

    private static TeamRecentMatch leagueMatch(int leagueId) {
        return new TeamRecentMatch(KICKOFF.minusDays(30), "Lig", "D", 0, null, null, null, null, null, null, true, leagueId, 2026);
    }

    @Test
    void anchorLimitsCornersCardsAndFirstHalfButDoesNotInventThem() {
        GoalBaseline baseline = new GoalBaseline(1.5, 1.0, 1.5, 1.1, 100, GoalBaseline.SEASON, null, null, false, 1.1, 10.0, 4.0, false);

        AiStatsResponse anchored = baseline.anchor(response(new AiMetric(15.0, "d", null)), 0.2, 0.25);

        assertThat(anchored.corners().expected()).isEqualTo(12.5);
        assertThat(anchored.yellowCards().expected()).isEqualTo(3.0);
        assertThat(anchored.firstHalfGoals().expected()).isCloseTo(1.38, within(0.005));
        assertThat(baseline.anchor(response(null), 0.2, 0.25).corners()).isNull();
    }

    private static AiStatsResponse response(AiMetric corners) {
        return new AiStatsResponse("", "", new AiMetric(1.5, "a", null), new AiMetric(1.0, "b", null), new AiMetric(2.4, "c", null), corners,
            new AiMetric(2.0, "e", null), null, null);
    }

    @Test
    void absenceSharesLowerOnlyCertainAbsences() {
        List<PlayerSeasonStats> stats = List.of(new PlayerSeasonStats(7, "Golcü", 15, 15, 1300, 9, 3, 7.5, 0, 0, 0),
            new PlayerSeasonStats(8, "Bek", 15, 15, 1350, 0, 3, 7.0, 0, 0, 0), new PlayerSeasonStats(9, "Kanat", 15, 10, 900, 3, 2, 7.1, 0, 0, 0));
        List<TeamAbsence> absences = List.of(
            new TeamAbsence("Ev", "Başka yazım", TeamAbsence.INJURED, new LocalizedText("Diz", "Knee"), 7, null, null, null),
            new TeamAbsence("Ev", "Kanat", TeamAbsence.DOUBTFUL, new LocalizedText("Kas", "Muscle"), null, null, null, null),
            new TeamAbsence("Dep", "Golcü", TeamAbsence.INJURED, new LocalizedText("Diz", "Knee"), null, null, null, null));

        List<TeamAbsence> shared = AbsenceImpact.withShares(absences, "Ev", stats);

        assertThat(shared.get(0).contributionShare()).isEqualTo(0.6);
        assertThat(shared.get(0).minutesShare()).isEqualTo(0.96);
        assertThat(shared.get(2).contributionShare()).isNull();
        // Şüpheli oyuncu sayılmaz: 1 - 0,2 × 0,6
        assertThat(AbsenceImpact.goalFactor(shared, "Ev", 0.2)).isCloseTo(0.88, within(1e-6));
        assertThat(AbsenceImpact.goalFactor(shared, "Dep", 0.2)).isEqualTo(1);

        GoalBaseline baseline = new GoalBaseline(2, 1, 1.5, 1.1, 100).withAbsences(0.88, 1);
        assertThat(baseline.home()).isEqualTo(1.76);
        assertThat(baseline.away()).isEqualTo(1.0);
        assertThat(baseline.absencesApplied()).isTrue();
        String prompt = ForecastPrompt.buildUser(match(), List.of(), List.of(),
            new AbsenceReport(AbsenceReport.READY, shared, List.of(), KICKOFF, null, null, null, null, null), new ForecastPrompt.Context(null, null, baseline, 0.2, 0.25, List.of()));
        assertThat(prompt).contains("gol ve asist payı %60, süre payı %96", "(eksiklerin ve ilk 11'in payı dahil)");
    }

    @Test
    void notesHoldOnlyKnownEffects() {
        List<TeamRecentMatch> busy = IntStream.rangeClosed(1, 4)
            .mapToObj(i -> new TeamRecentMatch(KICKOFF.minusDays(3L * i), "Lig", "W", 0, null, null, null, null, null, null)).toList();
        List<PlayerSeasonStats> players = List.of(new PlayerSeasonStats(7, "Penaltıcı", 15, 15, 1300, 9, 3, 7.5, 0, 0, 0, 4, 0));
        MatchNotes.Side home = new MatchNotes.Side("Ev", busy, players, new CoachRecord("Yeni Hoca", LocalDate.of(2026, 12, 8), List.of()));
        MatchNotes.Side away = new MatchNotes.Side("Dep", List.of(), List.of(), new CoachRecord("Eski Hoca", LocalDate.of(2024, 7, 1), List.of()));

        List<String> notes = MatchNotes.build(match(), home, away,
            List.of(new TeamAbsence("Ev", "x", TeamAbsence.SUSPENDED, null, 7, null, null, null)), 1234.0, MatchNotes.Setting.NONE);

        assertThat(notes).containsExactly("Yeni teknik direktör: Ev Yeni Hoca (12 gündür görevde).", "Maç yoğunluğu (son 14 gün): Ev 4 maç oynadı.",
            "Seyahat: Dep yaklaşık 1250 km yol geliyor.", "Penaltıcı: Ev Penaltıcı (4 penaltı golü, bu maçta eksik).");
        assertThat(MatchNotes.build(match(), away, away, List.of(), 120.0, MatchNotes.Setting.NONE)).isEmpty();
        assertThat(ForecastPrompt.buildUser(match(), List.of(), List.of(), null, new ForecastPrompt.Context(null, null, null, 0, 0, notes))).contains("- Seyahat: Dep");
    }
}
