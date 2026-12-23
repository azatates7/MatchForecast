using System.Text.Json;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Maçın ortamı ve kadronun beklentiye etkisi: tarafsız saha, seyircisiz maç, derbi, aradaki maçlar, resmi 11, kaleci / savunma eksiği, turu geçme, alt ligler.
public class MatchSettingTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 12, 20, 19, 0, 0, TimeSpan.Zero);

    private static MatchSummary Match(string round = "Regular Season - 16", int league = 203, string? venue = null, string? city = null) =>
        new(999, Kickoff, "Kupa", "Turkey", "Ev", "Dep", "NS", HomeTeamId: 1, AwayTeamId: 2, LeagueId: league, Season: 2026, Round: round, VenueName: venue, VenueCity: city);

    private static TeamRecentMatch Meeting(int daysAgo, int scored, int conceded, bool isHome = true, int league = 203) =>
        new(Kickoff.AddDays(-daysAgo), "Kupa", scored > conceded ? "W" : scored < conceded ? "L" : "D", Opponent: "Dep", IsHome: isHome, GoalsFor: scored, GoalsAgainst: conceded,
            VenueCity: "Istanbul", IsLeague: true, LeagueId: league, Season: 2026, VenueName: "Ev Stadı");

    [Theory]
    [InlineData("Final", 206, "Yeni Stadyum", "Konya", true)]
    [InlineData("Final", 206, "Ataturk Olimpiyat Stadi", "Istanbul", true)]
    [InlineData("Final", 206, "Ev Stadı", "Istanbul", false)]
    [InlineData("Final", 206, "İlçe Stadı", "İstanbul", false)]
    [InlineData("Final", 551, null, null, true)]
    [InlineData("Final", 529, null, null, false)]
    [InlineData("Final", 206, null, null, false)]
    [InlineData("Regular Season - 16", 203, "Yeni Stadyum", "Konya", false)]
    public void Neutral_OnlyWhenVenueIsNotTheHomeTeams(string round, int league, string? venue, string? city, bool expected) =>
        Assert.Equal(expected, VenueEffect.IsNeutral(Match(round, league, venue, city), [Meeting(10, 1, 0)]));

    [Fact]
    public void HomeAdvantage_IsRemovedOrReduced_AndTotalStaysClose()
    {
        var baseline = new GoalBaseline(1.5, 1.2, 1.5, 1.2, 100) { FirstHalf = 1.2 };

        var neutral = baseline.WithHomeAdvantage(0, "tarafsız");
        var closed = baseline.WithHomeAdvantage(VenueEffect.ClosedDoorsShare, "seyircisiz");

        Assert.Equal((1.34, 1.34), (neutral.Home, neutral.Away));
        Assert.Equal(1.19, neutral.FirstHalf);
        Assert.InRange(closed.Home, neutral.Home + 0.05, baseline.Home - 0.01);
        Assert.Equal(["tarafsız"], neutral.Adjustments);
        Assert.False(neutral.AbsencesApplied);
        Assert.Same(baseline, baseline.WithHomeAdvantage(1, "x"));
        Assert.Contains("(tarafsız)", ForecastPrompt.BuildUser(Match(), goalBaseline: neutral));
    }

    [Fact]
    public void HeadToHead_UsesLastFiveLeagueMeetings_BeforeTheMatch()
    {
        // Averaj 2 + 2 + 1 = 5, maç sayısı + 2 = 5: üs 1 × 0,04.
        List<TeamRecentMatch> meetings = [Meeting(100, 2, 0), Meeting(200, 3, 1, false), Meeting(300, 1, 0), Meeting(400, 0, 9, league: 206), Meeting(-1, 0, 9)];
        var factor = HeadToHead.Factor(meetings, Match(), 0.04);

        Assert.Equal(Math.Exp(0.04), factor, 9);
        Assert.Equal(1, HeadToHead.Factor([], Match(), 0.04));
        Assert.Equal(1, HeadToHead.Factor(meetings, Match(), 0));

        var season = new GoalBaseline(1.5, 1.2, 1.5, 1.2, 100) { Source = GoalBaselineSource.Season }.WithHeadToHead(factor);
        Assert.Equal((1.56, 1.15), (season.Home, season.Away));
        // Kupa ve puan durumu hesabında uygulanmaz.
        Assert.Equal(1.5, new GoalBaseline(1.5, 1.2, 1.5, 1.2, 100) { Source = GoalBaselineSource.Cup }.WithHeadToHead(factor).Home);
    }

    [Fact]
    public void Derby_RaisesOnlyYellowCards()
    {
        Assert.True(Derbies.IsDerby(645, 611) && Derbies.IsDerby(611, 645));
        Assert.False(Derbies.IsDerby(645, 1) || Derbies.IsDerby(null, 611));

        var derby = new GoalBaseline(1.5, 1.2, 1.5, 1.2, 100) { YellowCards = 4, Corners = 10 }.WithDerby(0.25);
        Assert.Equal((5, 10, 1.5), (derby.YellowCards, derby.Corners, derby.Home));
        Assert.Empty(new GoalBaseline(1.5, 1.2, 1.5, 1.2, 100).WithDerby(0.25).Adjustments);
    }

    [Fact]
    public void Notes_DescribeTheSetting()
    {
        var side = new MatchNotes.Side("Ev", [], [], null);
        var notes = MatchNotes.Build(Match(), side, side, [], null, new MatchNotes.Setting(true, true, true, [Meeting(200, 1, 1, false), Meeting(100, 2, 1)]));

        Assert.Equal(
        [
            "Derbi: iki takım arasında büyük rekabet var.", "Tarafsız saha: ev sahibi avantajı yok.", "Seyircisiz maç: ev sahibi avantajı azalır.",
            "Aradaki son 2 maç (Ev açısından, en yeni önce): G 2-1 (iç saha, 2026), B 1-1 (deplasman, 2026)."
        ], notes);
    }

    // 11 oyuncu 10'ar maçın hepsinde başladı; 12 numara yedek golcü, 13 numara yedek kaleci.
    private static readonly IReadOnlyList<PlayerSeasonStats> Squad =
    [
        .. Enumerable.Range(1, 11).Select(i => new PlayerSeasonStats(i, $"P{i}", 10, 10, 900, i == 11 ? 6 : 0, 0, 7)),
        new(12, "Yedek", 10, 0, 200, 4, 0, 7), new(13, "Yedek kaleci", 0, 0, 0, 0, 0, null)
    ];

    private static TeamLineup Lineup(IEnumerable<int> ids, string kind = TeamLineup.Official) =>
        new("Ev", "4-3-3", ids.Select(i => new LineupPlayer($"P{i}", null, i is 1 or 13 ? SquadPlayer.Goalkeeper : SquadPlayer.Attacker, i)).ToList(), kind);

    [Fact]
    public void Lineup_ComparesTodayWithTheUsualEleven()
    {
        // Golcü (payı 0,6) yok, yedeği (payı 0,4) var: 1 + 0,2 × (0,4 - 0,6)
        Assert.Equal(0.96, LineupStrength.Factor(Lineup([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12]), Squad, 0.2)!.Value, 6);
        Assert.Equal(1, LineupStrength.Factor(Lineup(Enumerable.Range(1, 11)), Squad, 0.2)!.Value, 6);
        Assert.Null(LineupStrength.Factor(Lineup(Enumerable.Range(1, 11), TeamLineup.Probable), Squad, 0.2));
        Assert.Null(LineupStrength.Factor(null, Squad, 0.2));

        Assert.True(LineupStrength.KeeperRested(Lineup([13, .. Enumerable.Range(2, 10)]), Squad));
        Assert.False(LineupStrength.KeeperRested(Lineup(Enumerable.Range(1, 11)), Squad));
        Assert.Null(LineupStrength.KeeperRested(null, Squad));
    }

    [Fact]
    public void KeeperAndDefenceAbsences_RaiseTheOpponentsGoals()
    {
        TeamAbsence Missing(string position, double minutes, string status = TeamAbsence.Injured) =>
            new("Ev", position, status, LocalizedText.Empty, Position: position) { MinutesShare = minutes };

        Assert.Equal(1.05, AbsenceImpact.OpponentFactor([Missing(SquadPlayer.Goalkeeper, 0.9)], "Ev", 0.05, 0.1), 6);
        Assert.Equal(1, AbsenceImpact.OpponentFactor([Missing(SquadPlayer.Goalkeeper, 0.1)], "Ev", 0.05, 0.1));
        Assert.Equal(1.05, AbsenceImpact.OpponentFactor([Missing(SquadPlayer.Defender, 1), Missing(SquadPlayer.Defender, 1)], "Ev", 0.05, 0.1), 6);
        Assert.Equal(1, AbsenceImpact.OpponentFactor([Missing(SquadPlayer.Defender, 1, TeamAbsence.Doubtful)], "Ev", 0.05, 0.1));
        Assert.Equal(1, AbsenceImpact.OpponentFactor([Missing(SquadPlayer.Goalkeeper, 0.9)], "Dep", 0.05, 0.1));
        // Resmi 11 biliniyorsa eksik listesine bakılmaz.
        Assert.Equal(1, AbsenceImpact.OpponentFactor([Missing(SquadPlayer.Goalkeeper, 0.9)], "Ev", 0.05, 0.1, false));
        Assert.Equal(1.05, AbsenceImpact.OpponentFactor([], "Ev", 0.05, 0.1, true), 6);
    }

    [Fact]
    public void Qualification_OnlyInTheDecidingMatch()
    {
        Assert.True(Qualification.Decides(Match("Quarter-finals", 206), null, []));
        Assert.True(Qualification.Decides(Match("Final", 2), null, []));
        Assert.True(Qualification.Decides(Match("Quarter-finals", 2), Meeting(7, 1, 0), []));
        Assert.False(Qualification.Decides(Match("Quarter-finals", 2), null, []));
        Assert.False(Qualification.Decides(Match("Semi-finals", 143), null, []));
        Assert.False(Qualification.Decides(Match("3rd Place Final", 206), null, []));
        Assert.False(Qualification.Decides(Match(), null, []));
        Assert.False(Qualification.Decides(Match("Group A - 3", 206), null, []));
        // Rövanş fikstürde görünüyorsa bu ilk maçtır.
        Assert.False(Qualification.Decides(Match("Quarter-finals", 206), null, [new TeamNextMatch(Kickoff.AddDays(7), "Kupa", 5, "Dep", false)]));
        // Sonraki maçlar listesinde bu maçın kendisi rövanş sayılmaz.
        Assert.True(Qualification.Decides(Match("Quarter-finals", 206), null, [new TeamNextMatch(Kickoff, "Kupa", 999, "Dep", true)]));
    }

    [Theory]
    [InlineData("Round of 16", 2, 0, 1, 1.15, 1)]
    [InlineData("3rd Qualifying Round", 848, 3, 1, 1, 1.15)]
    [InlineData("Play-offs", 3, 1, 1, 1, 1)]
    [InlineData("Final", 2, 0, 1, 1, 1)]
    [InlineData("League Stage - 4", 2, 0, 1, 1, 1)]
    [InlineData("Semi-finals", 143, 0, 1, 1, 1)]
    public void SecondLeg_RaisesTheTrailingTeam_OnlyInUefaTies(string round, int league, int scored, int conceded, double home, double away)
    {
        var firstLeg = Meeting(7, scored, conceded, false, league);

        Assert.Equal((home, away), SecondLeg.Factors(Match(round, league), firstLeg, [new TeamNextMatch(Kickoff, "Kupa", 999, "Dep", true)], 0.15));
        // Rövanşı daha oynanacaksa bu maç ilk maçtır (bulunan önceki maç lig aşamasındandır).
        Assert.Equal((1, 1), SecondLeg.Factors(Match(round, league), firstLeg, [new TeamNextMatch(Kickoff.AddDays(7), "Kupa", 5, "Dep", false)], 0.15));
        Assert.Equal((1, 1), SecondLeg.Factors(Match(round, league), null, [], 0.15));
    }

    [Fact]
    public void SecondLeg_IsWrittenToThePrompt()
    {
        var baseline = new GoalBaseline(1.6, 1.2, 1.55, 1.25, 0) { Source = GoalBaselineSource.Cup };
        var changed = baseline.WithSecondLeg(1.15, 1);

        Assert.Equal((1.84, 1.2), (changed.Home, changed.Away));
        Assert.Contains("(rövanş: ilk maçın skoru dahil)", ForecastPrompt.BuildUser(Match("Round of 16", 2), goalBaseline: changed));
        Assert.Same(baseline, baseline.WithSecondLeg(1, 1));
    }

    [Fact]
    public void Qualification_CountsExtraTimePenalties_AndFirstLeg()
    {
        Assert.Equal(0.5, Qualification.Home(1.4, 1.4, -0.1), 6);
        var single = Qualification.Home(1.8, 1.0, -0.1);
        Assert.InRange(single, 0.65, 0.75);
        Assert.True(Qualification.Home(1.8, 1.0, -0.1, 2) > 0.9);
        Assert.True(Qualification.Home(1.8, 1.0, -0.1, -2) < 0.3);

        var outcomes = Qualification.Apply(new OutcomeProbabilities(50, 25, 25, 50, null, null, null, null, []), 0.999);
        Assert.Equal((99, 1), (outcomes.QualifyHome, outcomes.QualifyAway));
    }

    [Fact]
    public void LeagueStrength_KnowsLowerLeagues()
    {
        Assert.Equal(-515, LeagueStrength.Offset(204));
        Assert.True(LeagueStrength.Offset(552) < LeagueStrength.Offset(205) && LeagueStrength.Offset(205) < LeagueStrength.Offset(204));
        Assert.Null(LeagueStrength.Offset(9999));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("\"true\"", true)]
    [InlineData("false", null)]
    [InlineData("null", null)]
    [InlineData("\"bilinmiyor\"", null)]
    public void ClosedDoors_OnlyWhenClearlyTrue(string raw, bool? expected) =>
        Assert.Equal(expected, GeminiAbsenceResearcher.Closed(JsonDocument.Parse(raw).RootElement));
}
