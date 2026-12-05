using System.Text.Json;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Api.Controllers;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Ana sayfa öne çıkan maçlar: araştırmadaki küresel ilgi puanı belirler; puanı olmayan maç yalnızca lige göre sıralanır.
public class FeaturedImportanceTests
{
    private static MatchSummary Match(string league, string country) =>
        new(1, DateTimeOffset.Now, league, country, "Home", "Away", "NS");

    [Fact]
    public void GlobalInterest_DecidesOrder_RegardlessOfLeague()
    {
        var tottenhamArsenal = FeaturedImportance.Score(Match("Premier League", "England"), 85);
        var newcastleSunderland = FeaturedImportance.Score(Match("Premier League", "England"), 72);
        var milanParma = FeaturedImportance.Score(Match("Serie A", "Italy"), 55);
        var erzurumKocaeli = FeaturedImportance.Score(Match("Süper Lig", "Turkey"), 15);

        Assert.True(tottenhamArsenal > newcastleSunderland && newcastleSunderland > milanParma && milanParma > erzurumKocaeli);
    }

    [Fact]
    public void ResearchedMatch_OutranksUnresearchedOne()
    {
        var researchedSmall = FeaturedImportance.Score(Match("Süper Lig", "Turkey"), 5);
        var unresearchedBigLeague = FeaturedImportance.Score(Match("Premier League", "England"), null);

        Assert.Equal(26, unresearchedBigLeague);
        Assert.True(researchedSmall > unresearchedBigLeague);
    }

    [Fact]
    public void NoInterest_UnknownLeague_ScoresZero() =>
        Assert.Equal(0, FeaturedImportance.Score(Match("Premier League", "Armenia"), null));

    [Theory]
    [InlineData("85", 85)]
    [InlineData("\"72\"", 72)]
    [InlineData("64.6", 65)]
    [InlineData("140", 100)]
    [InlineData("-3", 0)]
    [InlineData("null", null)]
    [InlineData("\"yüksek\"", null)]
    public void Interest_ParsesAndClamps(string json, int? expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(expected, GeminiAbsenceResearcher.Interest(doc.RootElement));
    }
}

public class AccuracySummaryRecentTests
{
    [Fact]
    public void Summarize_ReturnsLastTenEvaluatedMatches_EvenWithFewPicks()
    {
        var recent = Enumerable.Range(1, 15).Select(i => new AccuracyMatchResponse(i, DateTime.Now.AddHours(-i), "Süper Lig",
            "A", "B", "1-0", "0-0", "Home", 55, true, 5, 4, false)).ToList();
        var report = new AccuracyReportResponse(new DateOnly(2026, 11, 7), new DateOnly(2026, 12, 6),
            new AccuracyTotalsResponse(15, 15, 0, 0, 0, 10, 66.7, 0.2, 10, 8, 80, 60, 0), [], [], [], recent);

        var summary = AccuracySummaryController.Summarize(report);

        Assert.Null(summary.PickHitRate); // 10 < MinPicks
        Assert.Equal(Enumerable.Range(1, AccuracySummaryController.RecentCount), summary.Recent.Select(m => m.FixtureId));
    }
}