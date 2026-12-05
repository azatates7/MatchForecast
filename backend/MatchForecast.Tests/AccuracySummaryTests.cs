using MatchForecast.Api.Controllers;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Ana sayfa isabet şeridi: ayrıntılı rapordan özet; az örnekte oran verilmez.
public class AccuracySummaryTests
{
    private static AccuracyReportResponse Report(int picks, double? rate, params (string Market, int Picks, double? Rate)[] markets) =>
        new(new DateOnly(2026, 11, 6), new DateOnly(2026, 12, 5),
            new AccuracyTotalsResponse(100, 90, 5, 1, 4, 55, 61.1, 0.58, picks, (int)(picks * (rate ?? 0) / 100), rate, 64.0, 3),
            [], markets.Select(m => new AccuracyMarketResponse(m.Market, LocalizedText.Of(m.Market, m.Market), m.Picks, 0, m.Rate, 60)).ToList(),
            [], []);

    [Fact]
    public void Summarize_TakesMostPickedMarkets()
    {
        var summary = AccuracySummaryController.Summarize(Report(400, 66.2,
            ("Result", 90, 61.0), ("Goals", 120, 68.0), ("Btts", 80, 64.0), ("Corners", 70, 71.0), ("Cards", 40, 66.0), ("Empty", 200, null)));

        Assert.Equal(66.2, summary.PickHitRate);
        Assert.Equal(["Goals", "Result", "Btts", "Corners"], summary.Markets.Select(m => m.Market));
    }

    [Fact]
    public void Summarize_HidesRate_WhenTooFewPicks()
    {
        var summary = AccuracySummaryController.Summarize(Report(AccuracySummaryController.MinPicks - 1, 80, ("Result", 10, 80)));

        Assert.Null(summary.PickHitRate);
        Assert.Empty(summary.Markets);
    }
}