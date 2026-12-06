using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// İkinci yarı analizinin hesabı (SecondHalfBuilder) ve ilk yarı istatistiklerinin okunması.
public class SecondHalfTests
{
    private static readonly ForecastOptions Opt = new();
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 21, 50, 0, TimeSpan.FromHours(3));

    private static SecondHalfBuilder.AiResponse Ai(double home, double away, double corners = 4.6, double cards = 2.2) =>
        new(home, away, corners, cards, "Ev sahibi baskılı.", "Hosts pressing.");

    [Fact]
    public void Build_AddsHalftimeScoreToFinalOutcome()
    {
        // 1-0 önde ev sahibi, ikinci yarı beklentileri eşit: maç sonunda ev sahibi açık favori, beraberlik ikinci.
        var r = SecondHalfBuilder.Build(Ai(0.7, 0.7), 1, 0, null, Opt, Now);

        Assert.InRange(r.FinalHome + r.FinalDraw + r.FinalAway, 99, 101);
        Assert.True(r.FinalHome > r.FinalDraw && r.FinalDraw > r.FinalAway);
        Assert.All(r.LikelyFinalScores, s => Assert.True(s.Home >= 1)); // ilk yarı skoru korunur
        Assert.Equal((1, 0), (r.HalftimeHome, r.HalftimeAway));
        Assert.Equal(Now, r.GeneratedAt);
        Assert.Equal("Ev sahibi baskılı.", r.Summary.Tr);
    }

    [Fact]
    public void Build_SplitsNextGoalByExpectations()
    {
        var r = SecondHalfBuilder.Build(Ai(1.2, 0.4), 0, 0, null, Opt, Now);

        Assert.InRange(r.NextGoalHome + r.NextGoalAway + r.NoMoreGoals, 99, 101);
        Assert.True(r.NextGoalHome > 2 * r.NextGoalAway); // 1.2 / 0.4 = 3 kat
        Assert.InRange(r.NoMoreGoals + r.GoalYes, 99, 101); // "başka gol yok" = ikinci yarıda gol olmaması
        Assert.True(r.GoalYes > r.Over15);
    }

    [Fact]
    public void Build_UsesHalfLinesForCornersAndCards_AndClampsExtremes()
    {
        var r = SecondHalfBuilder.Build(Ai(9, -1, corners: 4.6, cards: 0.1), 2, 2, null, Opt, Now);

        Assert.Equal(4.5m, r.CornersLine);
        Assert.Equal(0.5m, r.YellowCardsLine);
        Assert.InRange(r.CornersOver, 40, 70);
        Assert.Equal(Opt.MaxTeamGoals / 2, r.ExpectedHomeGoals); // uç değer sıkıştırılır
        Assert.Equal(0.05, r.ExpectedAwayGoals);
    }

    [Theory]
    [InlineData(4.6, 4.5)]
    [InlineData(4.1, 4.5)]
    [InlineData(0.3, 0.5)]
    [InlineData(2.0, 2.5)]
    public void Line_IsHalfAboveWholePart(double expected, double line) =>
        Assert.Equal((decimal)line, SecondHalfBuilder.Line(expected));

    [Fact]
    public void Parse_ReadsJsonInsideText_AndRejectsMissingGoals()
    {
        var parsed = SecondHalfBuilder.Parse("""Tamam: ```json {"homeGoals": 0.9, "awayGoals": 0.5, "corners": 4.2, "yellowCards": 2, "summary": "a", "summaryEn": "b"} ```""");

        Assert.Equal((0.9, 0.5, 4.2, 2.0), (parsed.HomeGoals!.Value, parsed.AwayGoals!.Value, parsed.Corners!.Value, parsed.YellowCards!.Value));
        Assert.Throws<JsonException>(() => SecondHalfBuilder.Parse("""{"corners": 4}"""));
        Assert.Throws<JsonException>(() => SecondHalfBuilder.Parse("yok"));
    }

    [Fact]
    public void ParseStatistics_MatchesTeamsById_AndReadsPercentAndXg()
    {
        var match = new MatchSummary(1, Now, "Süper Lig", "Turkey", "Galatasaray", "Rizespor", "HT", HomeTeamId: 645, AwayTeamId: 1005);
        var root = JsonDocument.Parse("""
            { "response": [
              { "team": { "id": 1005 }, "statistics": [ { "type": "Total Shots", "value": 3 }, { "type": "Ball Possession", "value": "38%" },
                                                         { "type": "expected_goals", "value": "0.21" }, { "type": "Red Cards", "value": null } ] },
              { "team": { "id": 645 }, "statistics": [ { "type": "Total Shots", "value": 11 }, { "type": "Shots on Goal", "value": 5 },
                                                        { "type": "Ball Possession", "value": "62%" }, { "type": "Corner Kicks", "value": 6 },
                                                        { "type": "expected_goals", "value": "1.43" } ] } ] }
            """).RootElement;

        var s = ApiFootballOddsProvider.ParseStatistics(root, match)!;

        Assert.Equal((11, 5, 62, 6, 1.43), (s.Home.Shots!.Value, s.Home.ShotsOnTarget!.Value, s.Home.Possession!.Value, s.Home.Corners!.Value, s.Home.ExpectedGoals!.Value));
        Assert.Equal((3, 38, 0.21), (s.Away.Shots!.Value, s.Away.Possession!.Value, s.Away.ExpectedGoals!.Value));
        Assert.Null(s.Away.RedCards);
        Assert.Null(ApiFootballOddsProvider.ParseStatistics(JsonDocument.Parse("""{ "response": [] }""").RootElement, match));
    }

    [Fact]
    public void ParsePlayerRatings_MatchesTeams_SkipsUnrated_SortsByRating()
    {
        var match = new MatchSummary(1, Now, "Süper Lig", "Turkey", "Beşiktaş", "Samsunspor", "FT", HomeTeamId: 549, AwayTeamId: 3603);
        var root = JsonDocument.Parse("""
            { "response": [
              { "team": { "id": 3603 }, "players": [
                { "player": { "id": 11, "name": "Away Keeper", "photo": "p11.png" },
                  "statistics": [ { "games": { "minutes": 90, "number": 1, "position": "G", "rating": "6.9", "captain": true, "substitute": false },
                                    "goals": { "total": null, "assists": null } } ] } ] },
              { "team": { "id": 549 }, "players": [
                { "player": { "id": 21, "name": "Home Mid" },
                  "statistics": [ { "games": { "minutes": 90, "number": 8, "position": "M", "rating": "7.2", "captain": false, "substitute": false },
                                    "goals": { "total": 0, "assists": 1 } } ] },
                { "player": { "id": 22, "name": "Home Striker" },
                  "statistics": [ { "games": { "minutes": 30, "number": 9, "position": "F", "rating": "8.1", "captain": false, "substitute": true },
                                    "goals": { "total": 2, "assists": 0 } } ] },
                { "player": { "id": 23, "name": "Unused Sub" },
                  "statistics": [ { "games": { "minutes": null, "number": 30, "position": "D", "rating": null, "substitute": true } } ] } ] } ] }
            """).RootElement;

        var r = ApiFootballOddsProvider.ParsePlayerRatings(root, match)!;

        Assert.Equal(new[] { "Home Striker", "Home Mid" }, r.Home.Select(p => p.Name));
        Assert.Equal((8.1, true, 2, 30), (r.Home[0].Rating, r.Home[0].Substitute, r.Home[0].Goals, r.Home[0].Minutes!.Value));
        Assert.Equal((11, "Goalkeeper", true, 0), (r.Away.Single().PlayerId!.Value, r.Away[0].Position, r.Away[0].Captain, r.Away[0].Goals));
        Assert.Null(ApiFootballOddsProvider.ParsePlayerRatings(JsonDocument.Parse("""{ "response": [] }""").RootElement, match));
    }
}