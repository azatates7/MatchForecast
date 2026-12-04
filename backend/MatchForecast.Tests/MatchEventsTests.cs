using System.Text.Json;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// API-Football /fixtures/events ayrıştırması ve ilk yarı skoru.
public class MatchEventsTests
{
    private static readonly MatchSummary Match = new(10, DateTimeOffset.Now, "Bundesliga", "Germany", "Bayern", "Hertha", "2H",
        HomeGoals: 3, AwayGoals: 1, HomeTeamId: 157, AwayTeamId: 159);

    private static string Ev(int elapsed, int? extra, int teamId, string type, string detail, int? playerId, string? player,
        int? assistId = null, string? assist = null, string? comments = null) =>
        $$"""
        { "time": { "elapsed": {{elapsed}}, "extra": {{(extra?.ToString() ?? "null")}} }, "team": { "id": {{teamId}}, "name": "x" },
          "player": { "id": {{(playerId?.ToString() ?? "null")}}, "name": {{(player is null ? "null" : $"\"{player}\"")}} },
          "assist": { "id": {{(assistId?.ToString() ?? "null")}}, "name": {{(assist is null ? "null" : $"\"{assist}\"")}} },
          "type": "{{type}}", "detail": "{{detail}}", "comments": {{(comments is null ? "null" : $"\"{comments}\"")}} }
        """;

    private static JsonElement Response(params string[] events) =>
        JsonDocument.Parse($$"""{ "response": [ {{string.Join(",", events)}} ] }""").RootElement.Clone();

    private static TeamLineup Lineup(string team, params int[] ids) =>
        new(team, "4-3-3", ids.Select(i => new LineupPlayer($"P{i}", PlayerId: i)).ToList(), TeamLineup.Official);

    [Fact]
    public void ParsesGoalsCardsPenaltiesAndVar_InTimeOrder_WithRunningScore()
    {
        var root = Response(
            Ev(12, null, 157, "Goal", "Normal Goal", 2, "J. Kimmich"),
            Ev(2, null, 157, "Goal", "Normal Goal", 1, "M. Olise", 9, "H. Kane"),
            Ev(8, null, 159, "Card", "Yellow Card", 30, "N. Codjo-Evora", comments: "Foul"),
            Ev(22, null, 157, "Goal", "Penalty", 9, "H. Kane"),
            Ev(45, 2, 159, "Goal", "Normal Goal", 31, "K. Sessa"),
            Ev(45, 1, 159, "Var", "Goal cancelled", 31, "K. Sessa"),
            Ev(70, null, 159, "Goal", "Missed Penalty", 32, "F. Reese"),
            Ev(80, null, 159, "Card", "Second Yellow card", 30, "N. Codjo-Evora"),
            Ev(120, null, 157, "Goal", "Penalty", 9, "H. Kane", comments: "Penalty Shootout"), // atışlar dahil değil
            Ev(50, null, 999, "Card", "Yellow Card", 1, "Bilinmeyen takım"));                     // eşleşmeyen takım atlanır

        var events = ApiFootballOddsProvider.ParseEvents(root, Match, []);

        Assert.Equal(
            new[] { "2 Goal home 1-0", "8 YellowCard away ", "12 Goal home 2-0", "22 PenaltyGoal home 3-0", "45 Var away ",
                    "45 Goal away 3-1", "70 MissedPenalty away ", "80 SecondYellow away " },
            events.Select(e => $"{e.Minute} {e.Type} {e.Side} {e.Score}"));
        Assert.Equal(("M. Olise", "H. Kane"), (events[0].Player, events[0].Related));
        Assert.Equal("Foul", events[1].Detail);
        Assert.Equal((1, "Goal cancelled"), (events[4].Extra ?? 0, events[4].Detail));
    }

    [Fact]
    public void Substitution_UsesPlayersOnPitch_ToTellInFromOut()
    {
        var root = Response(
            Ev(46, null, 159, "subst", "Substitution 1", 40, "G. Nilsson", 41, "S. Gronning"),   // 41 ilk 11'de: çıkan 41
            Ev(60, null, 159, "subst", "Substitution 2", 42, "J. Thorsteinsson", 43, "F. Alfa"), // 42 ilk 11'de: çıkan 42
            Ev(75, null, 159, "subst", "Substitution 3", 40, "G. Nilsson", 44, "Yedek"));       // 40 sonradan girdi: çıkan 40

        var events = ApiFootballOddsProvider.ParseEvents(root, Match, [Lineup("Hertha", 41, 42, 45)]);

        Assert.Equal(new (string?, string?)[] { ("G. Nilsson", "S. Gronning"), ("F. Alfa", "J. Thorsteinsson"), ("Yedek", "G. Nilsson") },
            events.Select(e => (e.Player, e.Related)));
        Assert.All(events, e => Assert.Equal(MatchEventTypes.Substitution, e.Type));
    }

    [Fact]
    public void Substitution_WithoutLineups_TreatsPlayerAsOut()
    {
        var events = ApiFootballOddsProvider.ParseEvents(Response(Ev(60, null, 157, "subst", "Substitution 1", 1, "Out", 2, "In")), Match, []);

        Assert.Equal(("In", "Out"), (events[0].Player, events[0].Related));
    }

    [Theory]
    [InlineData(1, 1, "1-1")] // güncel skor 1-1: kendi kalesine gol rakibe yazılmış
    [InlineData(2, 0, "2-0")] // güncel skor 2-0: API golü atan takımın lehine saymış
    public void OwnGoal_Direction_FollowsCurrentScore(int home, int away, string expected)
    {
        var root = Response(
            Ev(10, null, 157, "Goal", "Normal Goal", 1, "A"),
            Ev(30, null, 157, "Goal", "Own Goal", 2, "B"));

        var events = ApiFootballOddsProvider.ParseEvents(root, Match with { HomeGoals = home, AwayGoals = away }, []);

        Assert.Equal(expected, events[^1].Score);
        Assert.Equal(MatchEventTypes.OwnGoal, events[^1].Type);
    }

    [Fact]
    public void ParseFixture_ReadsHalftimeScore()
    {
        using var doc = JsonDocument.Parse("""
            { "fixture": { "id": 1, "date": "2026-12-02T20:00:00+00:00", "status": { "short": "2H", "elapsed": 75 } },
              "league": { "name": "Bundesliga", "country": "Germany" },
              "teams": { "home": { "id": 157, "name": "Bayern" }, "away": { "id": 159, "name": "Hertha" } },
              "goals": { "home": 4, "away": 1 }, "score": { "halftime": { "home": 3, "away": 1 }, "fulltime": { "home": null, "away": null } } }
            """);

        var match = ApiFootballOddsProvider.ParseFixture(doc.RootElement);

        Assert.Equal((3, 1), (match.HalftimeHome, match.HalftimeAway));
    }
}