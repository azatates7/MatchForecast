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
        Assert.Equal(["Goals", "Result", "Btts", "Corners", "Cards"], summary.Markets.Select(m => m.Market));

        // Ana sayfadaki "Tahmin türüne göre" tablosu: tahmini olan bütün türler, en çok tahmin yapılan önce.
        Assert.Equal(["Empty", "Goals", "Result", "Btts", "Corners", "Cards"], summary.MarketStats!.Select(m => m.Market));
    }

    [Fact]
    public void Summarize_ResultAccuracy_NeedsEnoughEvaluatedMatches()
    {
        // Report: 90 değerlendirilen maç, maç sonucu isabeti %61,1.
        var summary = AccuracySummaryController.Summarize(Report(400, 66.2));

        Assert.Equal(90, summary.ResultMatches);
        Assert.Equal(61.1, summary.ResultAccuracy);

        var few = Report(10, 50) with { Totals = Report(10, 50).Totals with { Evaluated = AccuracySummaryController.MinResultMatches - 1 } };
        Assert.Null(AccuracySummaryController.Summarize(few).ResultAccuracy);
    }

    [Fact]
    public void Summarize_HidesRate_WhenTooFewPicks()
    {
        var summary = AccuracySummaryController.Summarize(Report(AccuracySummaryController.MinPicks - 1, 80, ("Result", 10, 80)));

        Assert.Null(summary.PickHitRate);
        Assert.Empty(summary.Markets);
    }

    [Fact]
    public void Summarize_Trend_FillsLast14Days_AndHidesThinDays()
    {
        var to = new DateOnly(2026, 12, 5);
        var report = Report(400, 66.2) with
        {
            Daily =
            [
                new AccuracyDayResponse(to.AddDays(-20), 30, 20, 66.7), // 14 günün dışında
                new AccuracyDayResponse(to.AddDays(-3), 12, 9, 75.0),
                new AccuracyDayResponse(to, AccuracySummaryController.MinDayPicks - 1, 4, 100.0)
            ]
        };

        var trend = AccuracySummaryController.Summarize(report).Daily!;

        Assert.Equal(AccuracySummaryController.TrendDays, trend.Count);
        Assert.Equal(to.AddDays(1 - AccuracySummaryController.TrendDays), trend[0].Date);
        Assert.Equal(to, trend[^1].Date);
        Assert.Equal(75.0, trend.Single(d => d.Date == to.AddDays(-3)).HitRate);
        Assert.Null(trend[^1].HitRate); // Az tahmin: çizgide boşluk
        Assert.Equal(1, trend.Count(d => d.HitRate is not null));
    }

    [Fact]
    public void Summarize_Calibration_TakesMostPickedBucketFrom60()
    {
        var report = Report(400, 66.2) with
        {
            Calibration =
            [
                new AccuracyBucketResponse(50, 59, 200, 110, 55.0, 55.0),
                new AccuracyBucketResponse(60, 69, 90, 60, 66.7, 64.0),
                new AccuracyBucketResponse(70, 79, 120, 86, 71.7, 74.0),
                new AccuracyBucketResponse(80, 89, AccuracySummaryController.MinBucketPicks - 1, 15, 78.9, 83.0)
            ]
        };

        Assert.Equal(70, AccuracySummaryController.Summarize(report).Calibration?.From);
        Assert.Null(AccuracySummaryController.Summarize(Report(400, 66.2)).Calibration);
    }
}