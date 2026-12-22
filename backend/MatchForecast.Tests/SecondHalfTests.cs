using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Common;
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
        Assert.All(r.LikelyFinalScores, s => Assert.True(s.Home >= 1)); // İlk yarı skoru korunur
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
        Assert.Equal(Opt.MaxTeamGoals / 2, r.ExpectedHomeGoals); // Uç değer sıkıştırılır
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
    public void ParsePlayerRatings_MatchesTeams_SkipsUnrated_StartersBeforeSubs()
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

        Assert.Equal(new[] { "Home Mid", "Home Striker" }, r.Home.Select(p => p.Name));
        Assert.Equal((8.1, true, 2, 30), (r.Home[1].Rating!.Value, r.Home[1].Substitute, r.Home[1].Goals, r.Home[1].Minutes!.Value));
        Assert.Null(r.HomeFormation); // Kadro verilmedi: mevkiye göre sıralı, saha yok
        Assert.Equal((11, "Goalkeeper", true, 0), (r.Away.Single().PlayerId!.Value, r.Away[0].Position, r.Away[0].Captain, r.Away[0].Goals));
        Assert.Null(ApiFootballOddsProvider.ParsePlayerRatings(JsonDocument.Parse("""{ "response": [] }""").RootElement, match));
    }

    // İlk 11 resmi kadro sırasıyla (kaleciden) ve dizilişle; kadro yoksa mevkiye göre; oyuna girenler en çok oynayan önce.
    [Fact]
    public void ParsePlayerRatings_OrdersStartersByLineup_ThenSubsByEntry()
    {
        var match = new MatchSummary(1, Now, "Süper Lig", "Turkey", "Home", "Away", "FT", HomeTeamId: 1, AwayTeamId: 2);
        static string P(int id, string name, string pos, int minutes, bool sub) =>
            $$"""{ "player": { "id": {{id}}, "name": "{{name}}" }, "statistics": [ { "games": { "minutes": {{minutes}}, "position": "{{pos}}", "rating": "7.0", "substitute": {{(sub ? "true" : "false")}} } } ] }""";
        var root = JsonDocument.Parse($$"""
            { "response": [
              { "team": { "id": 1 }, "players": [ {{P(9, "Striker", "F", 90, false)}}, {{P(5, "Back", "D", 90, false)}}, {{P(1, "Keeper", "G", 90, false)}},
                                                  {{P(12, "Late Sub", "M", 5, true)}}, {{P(14, "Early Sub", "F", 30, true)}} ] },
              { "team": { "id": 2 }, "players": [ {{P(20, "Away Mid", "M", 90, false)}}, {{P(21, "Away Keeper", "G", 90, false)}} ] } ] }
            """).RootElement;
        TeamLineup homeLineup = new("Home", "1-1", [new("Keeper", PlayerId: 1), new("Back", PlayerId: 5), new("Striker", PlayerId: 9)], TeamLineup.Official);

        var r = ApiFootballOddsProvider.ParsePlayerRatings(root, match, [homeLineup])!;

        Assert.Equal(new[] { "Keeper", "Back", "Striker", "Early Sub", "Late Sub" }, r.Home.Select(p => p.Name));
        Assert.Equal("1-1", r.HomeFormation);
        Assert.Equal(new[] { "Away Keeper", "Away Mid" }, r.Away.Select(p => p.Name));
        Assert.Null(r.AwayFormation);
    }

    [Fact]
    public void ParseStandings_PicksTheMatchGroup()
    {
        var match = new MatchSummary(1, Now, "MLS", "USA", "Columbus Crew", "New England", "NS", HomeTeamId: 1613, AwayTeamId: 1609);
        static string Row(int rank, int id, string name, int pts, string group) =>
            $$"""{ "rank": {{rank}}, "team": { "id": {{id}}, "name": "{{name}}", "logo": "l{{id}}.png" }, "points": {{pts}}, "goalsDiff": 3, "group": "{{group}}", "form": "WWDLW", "description": null, "all": { "played": 10, "win": 6, "draw": 2, "lose": 2, "goals": { "for": 15, "against": 12 } } }""";
        var root = JsonDocument.Parse($$"""
            { "response": [ { "league": { "name": "Major League Soccer", "standings": [
              [ {{Row(1, 1600, "LA Galaxy", 30, "Western Conference")}}, {{Row(2, 1601, "Seattle", 28, "Western Conference")}} ],
              [ {{Row(2, 1609, "New England", 25, "Eastern Conference")}}, {{Row(1, 1613, "Columbus Crew", 27, "Eastern Conference")}} ] ] } } ] }
            """).RootElement;

        var s = ApiFootballOddsProvider.PickGroup(ApiFootballOddsProvider.ParseStandingGroups(root), match)!;

        Assert.Equal(("Major League Soccer", "Eastern Conference"), (s.League, s.Group));
        Assert.Equal(new[] { "Columbus Crew", "New England" }, s.Rows.Select(x => x.Team));
        Assert.Equal((10, 6, 15, 12, 27, "WWDLW"), (s.Rows[0].Played, s.Rows[0].Win, s.Rows[0].GoalsFor, s.Rows[0].GoalsAgainst, s.Rows[0].Points, s.Rows[0].Form));
        Assert.Null(ApiFootballOddsProvider.PickGroup(ApiFootballOddsProvider.ParseStandingGroups(JsonDocument.Parse("""{ "response": [] }""").RootElement), match));
    }

    // Lig adını tekrarlayan grup adı ("UEFA Conference League") gizlenir; ayırt edici grup adı ("Group A") kalır.
    [Theory]
    [InlineData("UEFA Conference League", "UEFA Europa Conference League", true)]
    [InlineData("uefa europa conference league", "UEFA Europa Conference League", true)]
    [InlineData("Group A", "UEFA Europa Conference League", false)]
    [InlineData("League Stage", "UEFA Champions League", false)]
    [InlineData("Eastern Conference", "Major League Soccer", false)]
    public void RepeatsLeague_HidesOnlyRedundantGroupNames(string group, string league, bool expected) =>
        Assert.Equal(expected, ApiFootballOddsProvider.RepeatsLeague(group, league));

    // API substitute alanı oyuna girenler için de false gelebilir: ilk 11 resmi kadrodan belirlenir.
    [Fact]
    public void ParsePlayerRatings_UsesLineupForStarters_WhenSubstituteFlagIsMissing()
    {
        var match = new MatchSummary(1, Now, "La Liga", "Spain", "Home", "Away", "FT", HomeTeamId: 1, AwayTeamId: 2);
        static string P(int id, string name, string pos, int minutes) =>
            $$"""{ "player": { "id": {{id}}, "name": "{{name}}" }, "statistics": [ { "games": { "minutes": {{minutes}}, "position": "{{pos}}", "rating": "7.0", "substitute": false } } ] }""";
        var root = JsonDocument.Parse($$"""
            { "response": [
              { "team": { "id": 1 }, "players": [ {{P(1, "Keeper", "G", 90)}}, {{P(5, "Back", "D", 73)}}, {{P(6, "Sub Back", "D", 17)}} ] },
              { "team": { "id": 2 }, "players": [ {{P(20, "Away Keeper", "G", 90)}} ] } ] }
            """).RootElement;
        TeamLineup lineup = new("Home", "1-1", [new("Keeper", PlayerId: 1), new("Back", PlayerId: 5)], TeamLineup.Official);

        var r = ApiFootballOddsProvider.ParsePlayerRatings(root, match, [lineup])!;

        Assert.Equal(new[] { ("Keeper", false), ("Back", false), ("Sub Back", true) }, r.Home.Select(p => (p.Name, p.Substitute)));
        Assert.Equal("1-1", r.HomeFormation);
    }

    [Theory]
    [InlineData("Dani Mart\u00c3\u00adnez", "Dani Martínez")]
    [InlineData("Thomas M\u00c3\u00bcller", "Thomas Müller")]
    [InlineData("JO\u00c3O", "JO\u00c3O")]
    [InlineData("Jan Oblak", "Jan Oblak")]
    public void RepairMojibake_FixesDoubleEncodedNames(string input, string expected) =>
        Assert.Equal(expected, ApiFootballOddsProvider.RepairMojibake(input));

    [Fact]
    public void ParsePlayerNames_ExpandsAbbreviatedFirstName()
    {
        var root = JsonDocument.Parse("""
            { "response": [ { "player": { "id": 1, "name": "J. Oblak", "firstname": "Jan" } },
                            { "player": { "id": 2, "name": "Koke", "firstname": "Jorge" } } ] }
            """).RootElement;

        Assert.Equal(new[] { (1, "Jan Oblak"), (2, "Koke") }, ApiFootballOddsProvider.ParsePlayerNames(root));
    }

    [Fact]
    public void Prompt_ListsFirstHalfSubstitutions_WithKeyPlayerNote()
    {
        var match = new MatchSummary(1, Now, "Süper Lig", "Turkey", "Çorum FK", "Amed SK", "HT", HomeTeamId: 1, AwayTeamId: 2);
        var form = new TeamForm("Amed SK", "WWDLL", null, null, null, null,
            KeyPlayers: [new KeyPlayer(10, "D. Saba", 14, 16, 6, 2, 7.1)]);
        var baseline = new ForecastResult(match, LocalizedText.Of("ozet", "summary"), new OutcomeProbabilities(40, 30, 30, 50, null, null, null), [], [], Now,
            Absences: new AbsenceReport(AbsenceReport.Ready, [], [], Now, Form: [form]));
        MatchEvent[] events =
        [
            new(30, null, "away", MatchEventTypes.Substitution, "Furkan Soyalp", 11, "D. Saba", 10),
            new(40, null, "home", MatchEventTypes.YellowCard, "Umut", 20),
        ];

        var prompt = SecondHalfPrompt.BuildUser(match, baseline, null, events);

        Assert.Contains("- 30' Amed SK: oyuncu değişikliği (D. Saba => Furkan Soyalp)", prompt);
        Assert.Contains("İlk yarıdaki oyuncu değişiklikleri", prompt);
        Assert.Contains("- Amed SK: 1 değişiklik", prompt);
        Assert.Contains("30': çıkan D. Saba, giren Furkan Soyalp, 45. dakikadan önce; çıkan kilit oyuncu: sezonda 14/16 maçta ilk 11, 6 gol, 2 asist", prompt);
        Assert.DoesNotContain("- Çorum FK:", prompt);
    }
}