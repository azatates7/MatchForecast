using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatchForecast.Tests;

// Kalibrasyon (geçmiş isabete göre olasılık düzeltmesi) ve seçimdeki grup alt sınırları.
public class ForecastCalibrationTests
{
    private static readonly ForecastOptions Options = new() { CalibrationMinSamples = 30, CalibrationStrength = 50, CalibrationMaxShift = 6 };

    // n tahmin, ortalama güven `confidence`, `hits` tanesi tuttu.
    private static IEnumerable<AccuracyReportBuilder.SettledPick> Picks(string market, int confidence, int n, int hits) =>
        Enumerable.Range(0, n).Select(i => new AccuracyReportBuilder.SettledPick(market, confidence, i < hits));

    [Fact]
    public void Apply_ShiftsBucket_TowardsObservedHitRate_ShrunkBySampleSize()
    {
        // 100 tahmin, %74 dedik, %82 tuttu: fark +8; 100 / (100 + 50) = 2/3 uygulanır => +5,3
        var calibration = ForecastCalibration.Build(Picks("Goals Over/Under", 74, 100, 82), Options);

        Assert.Equal(79, calibration.Apply("Goals Over/Under", 74));
        Assert.Equal(55, calibration.Apply("Goals Over/Under", 55)); // Başka aralık: düzeltme yok
        Assert.Equal(74, calibration.Apply("Match Winner", 74));     // Başka tür: düzeltme yok
    }

    [Fact]
    public void Build_SkipsBuckets_WithTooFewSamples_AndCapsShift()
    {
        var few = ForecastCalibration.Build(Picks("Match Winner", 65, 20, 20), Options);
        var extreme = ForecastCalibration.Build(Picks("Match Winner", 65, 1000, 1000), Options);

        Assert.Equal(0, few.Count);
        Assert.Equal(71, extreme.Apply("Match Winner", 65)); // +35 yerine en fazla +6
    }

    [Fact]
    public void Select_UsesCalibratedPercent_AndKeepsRawConfidence()
    {
        var ai = new AiStatsResponse("", "", new AiMetric(1.6, "a"), new AiMetric(1.0, "b"), new AiMetric(1.1, "c"),
            new AiMetric(10.2, "d"), new AiMetric(4.6, "e"), new AiMetric(0.2, "f"));
        var projection = ProjectionBuilder.Build(ai, Options, NullLogger.Instance);
        var plain = PredictionSelector.Select(projection, Options);
        var first = plain[0];
        var calibration = ForecastCalibration.Build(Picks(first.Market, first.Confidence, 300, 300 * Math.Max(0, first.Confidence - 10) / 100), Options);

        var calibrated = PredictionSelector.Select(projection, Options, calibration);

        Assert.All(plain, p => Assert.Null(p.RawConfidence));
        Assert.NotEmpty(calibrated);
        // Gösterilen yüzde, saklanan ham yüzdenin düzeltilmiş halidir (ilk seçeneğin aralığında −6, diğerlerinde aynı).
        Assert.All(calibrated, p => Assert.Equal(calibration.Apply(p.Market, p.RawConfidence!.Value), p.Confidence));
        Assert.Equal(first.Confidence - 6, calibration.Apply(first.Market, first.Confidence));
    }

    [Fact]
    public void Select_DropsGroup_BelowItsMinimum()
    {
        var ai = new AiStatsResponse("", "", new AiMetric(1.6, "a"), new AiMetric(1.0, "b"), new AiMetric(1.1, "c"),
            new AiMetric(10.2, "d"), new AiMetric(4.6, "e"), new AiMetric(0.2, "f"));
        var projection = ProjectionBuilder.Build(ai, Options, NullLogger.Instance);
        var strict = new ForecastOptions { GroupMinProbability = new() { ["MatchWinner"] = 99, ["DoubleChance"] = 99 } };

        var picks = PredictionSelector.Select(projection, strict);

        Assert.DoesNotContain(picks, p => p.Market is "Match Winner" or "Double Chance");
    }
}