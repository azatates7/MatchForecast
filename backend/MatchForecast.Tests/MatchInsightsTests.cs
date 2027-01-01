using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Tahminin yanındaki ek bilgiler: gol atma ihtimali, oynarsa / oynamazsa, maçın önemi, yedek kadro, duran top, belirsizlik.
public class MatchInsightsTests
{
    private static readonly DateTimeOffset Kickoff = new(2027, 5, 9, 20, 0, 0, TimeSpan.FromHours(3));
    private static readonly MatchSummary League = new(1, Kickoff, "Süper Lig", "Turkey", "Ev", "Dep", "NS", HomeTeamId: 1, AwayTeamId: 2, LeagueId: 203, Season: 2026,
        Round: "Regular Season - 34");

    private static PlayerSeasonStats Player(int id, int goals, int assists = 0, int minutes = 2700, int penalties = 0) =>
        new(id, $"Oyuncu {id}", 30, 30, minutes, goals, assists, null, PenaltiesScored: penalties, PenaltiesMissed: penalties > 0 ? 1 : 0);

    private static InsightSide Side(string team, int id, double goals, params PlayerSeasonStats[] players) => new(team, id, goals, players, null, [], [], null);

    private static TeamLineup Official(string team, params int[] ids) =>
        new(team, null, ids.Concat(Enumerable.Range(900, 11 - ids.Length)).Select(i => new LineupPlayer($"O{i}", i, null, i)).ToList(), TeamLineup.Official, null, []);

    [Fact]
    public void ScorerChances_RanksBothTeams_AndLeavesOutCertainAbsences()
    {
        var home = Side("Ev", 1, 2.4, Player(10, 20), Player(11, 9), Player(12, 5));
        var away = Side("Dep", 2, 0.8, Player(20, 12), Player(21, 4));
        var absences = new[] { new TeamAbsence("Ev", "Oyuncu 11", TeamAbsence.Injured, LocalizedText.Of("x", null), 11) };

        var top = ScorerChances.Top(home, away, absences);

        Assert.Equal(4, top.Count);
        Assert.Equal(("Ev", 10, 20), (top[0].Team, top[0].PlayerId, top[0].Goals));
        Assert.DoesNotContain(top, s => s.PlayerId == 11);
        Assert.Contains(top, s => s.Team == "Dep");
        Assert.True(top.Zip(top.Skip(1)).All(p => p.First.Probability >= p.Second.Probability));
        // Takımın 2,4 golünün tamamı iki oyuncuya kalsa bile tek oyuncunun ihtimali takımınkini geçemez.
        Assert.InRange(top[0].Probability, 40, 90);
    }

    // Sayılar v2'deki MatchInsightsTest.sameNumbersAsV1 ile aynıdır: iki sürüm aynı sonucu vermelidir.
    [Fact]
    public void Insights_GiveTheSameNumbersAsV2()
    {
        var home = Side("Ev", 1, 2.4, Player(10, 20, 2), Player(11, 9, 6), Player(12, 5, 1));
        var away = Side("Dep", 2, 0.8, Player(20, 12), Player(21, 4, 3));
        var absences = new[]
        {
            new TeamAbsence("Ev", "Oyuncu 11", TeamAbsence.Doubtful, LocalizedText.Of("x", null), 11),
            new TeamAbsence("Dep", "Oyuncu 20", TeamAbsence.Injured, LocalizedText.Of("x", null), 20)
        };

        Assert.Equal([(10, 73, false), (21, 50, false), (12, 35, false), (11, 29, true)],
            ScorerChances.Top(home, away, absences).Select(s => (s.PlayerId, s.Probability, s.Doubtful)));
        var impacts = PlayerImpacts.Of(home, away, absences, 0.2, -0.1);
        Assert.Equal([(11, 35, true), (21, 37, false)], impacts.Select(i => (i.PlayerId, i.ContributionShare, i.Doubtful)));
        Assert.Equal(new OutcomePercents(72, 18, 10), impacts[0].With);
        var range = ForecastRanges.Of(1.6, 1.1, -0.1, null, officialLineups: false);
        Assert.Equal((new OutcomePercents(33, 22, 14), new OutcomePercents(64, 31, 39)), (range.Low, range.High));
    }

    // Resmi 11 varsa sezon süresi değil 11 sayılır: yedek kalan golcünün ihtimali düşer.
    [Fact]
    public void ScorerChances_UsesTheOfficialLineup()
    {
        var players = new[] { Player(10, 15), Player(11, 15) };
        var side = Side("Ev", 1, 1.8, players) with { Lineup = Official("Ev", 10) with { Substitutes = [new LineupPlayer("O11", 11, null, 11)] } };

        var top = ScorerChances.Top(side, Side("Dep", 2, 1), []);

        Assert.Equal([10, 11], top.Select(s => s.PlayerId));
        Assert.True(top[0].Probability > 2 * top[1].Probability);
        Assert.Empty(ScorerChances.Top(Side("Ev", 1, 1.5, Player(10, 3)), Side("Dep", 2, 1), []));
    }

    [Fact]
    public void PlayerImpacts_PicksOnePlayerPerTeam_DoubtfulFirst()
    {
        var home = Side("Ev", 1, 1.6, Player(10, 15, 5), Player(11, 6, 4), Player(12, 5, 5));
        var away = Side("Dep", 2, 1.1, Player(20, 10, 6), Player(21, 4, 4));
        var absences = new[]
        {
            new TeamAbsence("Ev", "Oyuncu 11", TeamAbsence.Doubtful, LocalizedText.Of("x", null), 11),
            new TeamAbsence("Dep", "Oyuncu 20", TeamAbsence.Suspended, LocalizedText.Of("x", null), 20)
        };

        var impacts = PlayerImpacts.Of(home, away, absences, 0.2, -0.1);

        Assert.Equal([("Ev", 11, true, 25), ("Dep", 21, false, 33)], impacts.Select(i => (i.Team, i.PlayerId, i.Doubtful, i.ContributionShare)));
        Assert.True(impacts[0].Without.Home < impacts[0].With.Home);
        Assert.True(impacts[1].Without.Away < impacts[1].With.Away);
        Assert.All(impacts, i => Assert.Equal(100, i.Without.Home + i.Without.Draw + i.Without.Away));
        Assert.Empty(PlayerImpacts.Of(Side("Ev", 1, 1.6), Side("Dep", 2, 1.1), [], 0.2, -0.1));
    }

    // 18 takım, 33 maç oynandı, bir maç kaldı.
    private static LeagueStandings Table(int played = 33, params (int Id, int Points, string? Zone)[] rows) =>
        new("Süper Lig", null, rows.Select((r, i) => new StandingRow(i + 1, r.Id, $"T{r.Id}", null, played, 0, 0, 0, 0, 0, 0, r.Points, null, r.Zone)).ToList());

    private static LeagueStandings LastRound(int leaderPoints, int home, int away) =>
        Table(33, Enumerable.Range(1, 18).Select(i => (i == 1 ? home : i == home ? 1 : i == 18 ? away : i == away ? 18 : i,
            i == 1 ? leaderPoints : i <= 4 ? 70 - i : i <= 15 ? 50 - i : 28 - i,
            i <= 4 ? "Promotion - Champions League" : i >= 16 ? "Relegation" : (string?)null)).ToArray());

    [Theory]
    [InlineData(80, SeasonStakes.Champion, InsightLevels.Low)]
    [InlineData(70, SeasonStakes.Title, InsightLevels.High)]
    public void SeasonStakes_ReadsTheTable(int leaderPoints, string leader, string level)
    {
        var stakes = SeasonStakes.Of(League, LastRound(leaderPoints, 1, 2));

        Assert.Equal((leader, level, 1), (stakes[0].Kind, stakes[0].Level, stakes[0].MatchesLeft));
        Assert.Equal((SeasonStakes.Relegated, InsightLevels.Low), (stakes[1].Kind, stakes[1].Level));
        Assert.Equal(leader == SeasonStakes.Champion ? 1.3 : 1, SeasonStakes.ConcedeFactor(stakes, "Ev", 203));
        Assert.Equal(1, SeasonStakes.ConcedeFactor(stakes, "Dep", 203));
        Assert.Equal(1, SeasonStakes.ConcedeFactor(stakes, "Ev", 204));
    }

    [Fact]
    public void SeasonStakes_GivesThePointGaps()
    {
        // Lider 40, 2. 36, Avrupa bölgesinin sonu 30, dışındakiler 28, düşme hattı 10 puan.
        var table = Table(16, Enumerable.Range(1, 18).Select(i => (i is 2 ? 1 : i is 5 ? 2 : 100 + i, i == 1 ? 40 : i == 2 ? 36 : i <= 4 ? 30 : i <= 15 ? 28 : 10,
            i <= 4 ? "Promotion - Champions League" : i >= 16 ? "Relegation" : (string?)null)).ToArray());

        var stakes = SeasonStakes.Of(League, table);

        Assert.Equal(new TeamStakes("Ev", SeasonStakes.Title, InsightLevels.High, 2, 18, 4, SeasonStakes.Europe, true, 8, 26), stakes[0]);
        Assert.Equal(new TeamStakes("Dep", SeasonStakes.TopPlaces, InsightLevels.Medium, 5, 18, 12, SeasonStakes.Europe, false, 2, 18), stakes[1]);
    }

    [Fact]
    public void SeasonStakes_SeparatesNothingToPlayForFromTheRelegationFight_AndSkipsCups()
    {
        var table = Table(33, Enumerable.Range(1, 18).Select(i => (i is 8 ? 1 : i is 15 ? 2 : 100 + i, i <= 4 ? 70 - i : i <= 14 ? 50 : i == 15 ? 31 : 30,
            i <= 4 ? "Promotion - Champions League" : i >= 16 ? "Relegation" : (string?)null)).ToArray());

        Assert.Equal([SeasonStakes.Nothing, SeasonStakes.Relegation], SeasonStakes.Of(League, table).Select(s => s.Kind));
        Assert.Empty(SeasonStakes.Of(League with { Round = "Quarter-finals" }, table));
        Assert.Empty(SeasonStakes.Of(League, null));
        Assert.All(SeasonStakes.Of(League, table with { Rows = table.Rows.Select(r => r with { Played = 5 }).ToList() }), s => Assert.Equal(SeasonStakes.Early, s.Kind));
    }

    private static TeamRecentMatch Recent(int daysAgo, int league, int fixture = 0) =>
        new(Kickoff.AddDays(-daysAgo), "Lig", "W", fixture, IsHome: true, IsLeague: true, LeagueId: league, Season: 2026);

    [Fact]
    public void CupRotations_ListsReasons_AndPrefersTheOfficialLineup()
    {
        var cup = League with { League = "Türkiye Kupası", LeagueId = 206, Round = "4th Round" };
        var home = Side("Ev", 1, 2) with { Recent = [Recent(5, 203)], Next = [new TeamNextMatch(Kickoff.AddDays(3), "UEFA Champions League", 5)] };
        var away = Side("Dep", 2, 1) with { Recent = [Recent(5, 205)] };

        var rows = CupRotations.Of(cup, home, away, derby: false);

        Assert.Equal((InsightLevels.High, InsightLevels.Low), (rows[0].Level, rows[1].Level));
        Assert.Equal([CupRotations.LowerLeagueOpponent, CupRotations.EuropeanNext, CupRotations.EarlyRound], rows[0].Reasons);
        var official = CupRotations.Of(cup, home with { RestedRegulars = 2 }, away, false)[0];
        Assert.Equal((InsightLevels.Medium, 2, CupRotations.OfficialLineup), (official.Level, official.Rested, official.Reasons.Single()));
        Assert.Empty(CupRotations.Of(League, home, away, false));
    }

    // Muhtemel 11'de as oyuncu eksikse seviye yükselir; ligi listede olmayan rakip alt ligden sayılır.
    [Fact]
    public void CupRotations_ProbableLineupAndUnknownLeagueRaiseTheLevel()
    {
        var cup = League with { League = "Türkiye Kupası", LeagueId = 206, Round = "4th Round" };
        var home = Side("Ev", 1, 2) with { Recent = [Recent(5, 203)], ProbableRested = 2 };
        var away = Side("Dep", 2, 1) with { Recent = [Recent(5, 9999)] };

        var rows = CupRotations.Of(cup, home, away, derby: false);

        Assert.Equal((InsightLevels.Medium, 2, InsightLevels.Low), (rows[0].Level, rows[0].Rested, rows[1].Level));
        Assert.Equal([CupRotations.ProbableLineup, CupRotations.LowerLeagueOpponent, CupRotations.EarlyRound], rows[0].Reasons);
        Assert.Equal(InsightLevels.High, CupRotations.Of(cup, home with { Recent = [], ProbableRested = 4 }, away, derby: true)[0].Level);
    }

    [Fact]
    public async Task SetPieces_AveragesCorners_AndNeedsThreeMatches()
    {
        var side = Side("Ev", 1, 2, Player(10, 8, penalties: 3)) with { Recent = [Recent(3, 203, 31), Recent(9, 203, 32), Recent(15, 203, 33)] };
        Task<MatchXg?> Load(int id) => Task.FromResult<MatchXg?>(id == 32 ? new MatchXg(7, null, 1, null, 2, 9) : new MatchXg(1, null, 7, null, 6, 4));

        var goals = new GoalTypes(15, 20, 5, 3);
        var strength = await SetPieces.OfAsync(side, Kickoff, Load, goals);

        Assert.Equal(new SetPieceStrength("Ev", 7, 3.3, 3, 3, InsightLevels.High, 1, goals), strength);
        Assert.Equal(new SetPieceStrength("Ev", null, null, 0, 3, null, 1), await SetPieces.OfAsync(side, Kickoff, _ => Task.FromResult<MatchXg?>(null)));
        Assert.Null(await SetPieces.OfAsync(Side("Ev", 1, 2), Kickoff, Load));
    }

    // Kaynak atılan penaltıyı vermiyorsa (Bzzoiro) aramadaki sayı kullanılır; o da yoksa kaçan tek başına yazılmaz.
    [Fact]
    public async Task SetPieces_UseResearchedPenalties_WhenTheSourceHasNone()
    {
        Task<MatchXg?> None(int id) => Task.FromResult<MatchXg?>(null);
        Task<MatchXg?> Load(int id) => Task.FromResult<MatchXg?>(new MatchXg(1, null, 7, null, 6, 4));
        var unknown = Side("Ev", 1, 2, Player(10, 8) with { PenaltiesScored = null, PenaltiesMissed = 1 }) with { Recent = [Recent(3, 203, 31), Recent(9, 203, 32), Recent(15, 203, 33)] };
        var researched = new TeamPenalties("Ev", 4, null, "Oyuncu 10", 3);

        Assert.Equal(new SetPieceStrength("Ev", null, null, 0, 4, null), await SetPieces.OfAsync(unknown, Kickoff, None, researched: researched));
        Assert.Null(await SetPieces.OfAsync(unknown, Kickoff, None));

        var corners = await SetPieces.OfAsync(unknown, Kickoff, Load);

        Assert.Equal((3, null, null), (corners!.Matches, corners.PenaltyGoals, corners.PenaltiesMissed));

        var known = unknown with { Players = [Player(10, 8, penalties: 2)] };

        Assert.Equal(2, (await SetPieces.OfAsync(known, Kickoff, None, researched: researched))!.PenaltyGoals);
    }

    [Fact]
    public void ForecastRanges_WidenWhenDataIsMissing()
    {
        var full = ForecastRanges.Of(1.6, 1.1, -0.1, GoalBaselineSource.Season, officialLineups: true);
        var poor = ForecastRanges.Of(1.6, 1.1, -0.1, null, officialLineups: false);
        var middle = PlayerImpacts.Percents(1.6, 1.1, -0.1);

        Assert.InRange(middle.Home, full.Low.Home, full.High.Home);
        Assert.InRange(middle.Draw, full.Low.Draw, full.High.Draw);
        Assert.True(poor.High.Home - poor.Low.Home > full.High.Home - full.Low.Home);
        Assert.Equal((InsightLevels.Low, InsightLevels.High), (full.Level, poor.Level));
        Assert.Equal([ForecastRanges.NoOfficialLineup, ForecastRanges.NoSeasonData], poor.Reasons);
    }
}
