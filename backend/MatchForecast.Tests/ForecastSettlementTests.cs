using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Bitmiş maç kartı ("Tahmin nasıl sonuçlandı ?"): seçenekler isabet raporuyla aynı kuralla değerlendirilir.
public class ForecastSettlementTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 12, 6, 20, 0, 0, TimeSpan.FromHours(3));

    private static ForecastResult Forecast(DateTimeOffset generatedAt, bool lineups = false) => new(
        new MatchSummary(7, Kickoff, "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "FT"),
        LocalizedText.Of("özet", "summary"),
        new OutcomeProbabilities(52, 26, 22, 54, 45, 38, 17),
        [
            new StatProjection(StatMetric.HomeGoals, LocalizedText.Of("Ev", "Home"), 1.74m, 0, 4, [], LocalizedText.Of("", "")),
            new StatProjection(StatMetric.AwayGoals, LocalizedText.Of("Dep", "Away"), 1.12m, 0, 3, [], LocalizedText.Of("", ""))
        ],
        [
            Pick(2, "Goals Over/Under", "Over 2.5", 57),
            Pick(1, "Match Winner", "Home", 52),
            Pick(3, "Yellow Cards Over/Under", "Over 3.5", 63),
            Pick(4, "Both Teams Score", "No", 51)
        ],
        generatedAt,
        Lineups: lineups ? [new TeamLineup("Galatasaray", "4-2-3-1", [], TeamLineup.Official), new TeamLineup("Fenerbahçe", "4-3-3", [], TeamLineup.Official)] : null);

    private static Prediction Pick(int rank, string market, string selection, int confidence) =>
        new(rank, LocalizedText.Of(selection, selection), market, selection, confidence, LocalizedText.Of("", ""));

    [Fact]
    public void Build_SettlesPicksInRankOrder_AndCountsOnlyDecided()
    {
        var result = new MatchResult { FixtureId = 7, Status = "FT", HomeGoals = 2, AwayGoals = 1, HalfTimeHomeGoals = 1, HalfTimeAwayGoals = 0 };

        var s = ForecastSettlement.Build(Forecast(Kickoff.AddMinutes(-62), lineups: true), result)!;

        Assert.Equal([1, 2, 3, 4], s.Picks.Select(p => p.Rank));
        Assert.Equal(new bool?[] { true, true, null, false }, s.Picks.Select(p => p.Hit)); // sarı kart istatistiği yok
        Assert.Equal((2, 3), (s.Hits, s.Settled));
        Assert.True(s.BeforeKickoff);
        Assert.True(s.WithLineups);
        Assert.Equal((1.74m, 1.12m), (s.ExpectedHome, s.ExpectedAway));
        Assert.Equal((1, 0), (s.HalfTimeHomeGoals, s.HalfTimeAwayGoals));
    }

    [Fact]
    public void Build_FlagsForecastRefreshedAfterKickoff()
    {
        var result = new MatchResult { FixtureId = 7, Status = "FT", HomeGoals = 0, AwayGoals = 0 };

        Assert.False(ForecastSettlement.Build(Forecast(Kickoff.AddMinutes(30)), result)!.BeforeKickoff);
    }

    [Theory]
    [InlineData("FT", true)]
    [InlineData("AET", false)] // maç bilgisindeki skor uzatmayı içerir; kayıt beklenir
    [InlineData("PST", false)]
    public void FromMatch_UsesListScore_OnlyForRegularTime(string status, bool expected)
    {
        var match = new MatchSummary(7, Kickoff, "Süper Lig", "Turkey", "A", "B", status, HomeGoals: 2, AwayGoals: 1, HalftimeHome: 1, HalftimeAway: 1);

        var result = ForecastSettlement.FromMatch(match);

        Assert.Equal(expected, result is not null);
        if (expected)
            Assert.Equal((2, 1, 1, 1), (result!.HomeGoals, result.AwayGoals, result.HalfTimeHomeGoals, result.HalfTimeAwayGoals));
    }
}