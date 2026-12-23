using MatchForecast.Api.Services.Forecast;

namespace MatchForecast.Tests;

// AI çağrılarının zaman aralıklı çalışmalara (toplu / tekil) toplanması.
public class AiUsageRunsTests
{
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(10);
    private static readonly DateTime Day = new(2026, 12, 13, 2, 0, 0);

    // Sabit dizi her çağrıda yeniden oluşturulmasın (Sonar / CA1861).
    private static readonly int[] ExpectedCallCounts = [1, 2, 2];

    // at: çağrının bittiği an; durationSeconds: süresi.
    private static AiUsageRunRow Row(DateTime at, int fixtureId = 1, string purpose = "Forecast", string model = "m", bool success = true, int seconds = 10) =>
        new(at, fixtureId, purpose, "Gemini", model, success, 100, 50, purpose == "Absences" ? 1 : 0, seconds * 1000, 0.01m);

    [Fact]
    public void Build_GroupsConsecutiveCalls_IntoOneBatchWithTimeRange()
    {
        var rows = new[] { Row(Day.AddSeconds(10), 1), Row(Day.AddSeconds(25), 2), Row(Day.AddSeconds(40), 3, success: false) };

        var run = Assert.Single(AiUsageRuns.Build(rows, Gap, 100));

        Assert.Equal(3, run.Calls);
        Assert.Equal(1, run.Failures);
        Assert.Equal(2, run.Fixtures); // Tahmini üretilemeyen maç sayılmaz
        Assert.Equal(300, run.InputTokens);
        Assert.Equal(0.03m, run.EstimatedCostUsd);
        // Başlangıç: ilk çağrının bitişi − süresi (02:00:00); bitiş: son çağrının bitişi.
        Assert.Equal(Day, run.Start.DateTime);
        Assert.Equal(Day.AddSeconds(40), run.End.DateTime);
        Assert.Equal(40_000, run.ElapsedMs);
        Assert.Equal(TimeSpan.FromHours(3), run.Start.Offset);
    }

    [Fact]
    public void Build_CountsEachForecastMatchOnce_InTheRunOfItsLastForecast()
    {
        // Gece iki maç; 1 numaralı maç maçtan birkaç saat önce yeniden üretilir, son deneme ise başarısızdır.
        AiUsageRunRow[] rows =
        [
            Row(Day, 1), Row(Day.AddSeconds(20), 2), Row(Day.AddHours(15), 1), Row(Day.AddHours(16), 1, success: false),
            Row(Day, 1, purpose: "Absences"), Row(Day.AddHours(15), 1, purpose: "Absences")
        ];

        var runs = AiUsageRuns.Build(rows, Gap, 100);

        Assert.Equal([(1, 0), (1, 1), (2, 1)], runs.Where(x => x.Purpose == "Forecast").Select(x => (x.Calls, x.Fixtures)));
        Assert.Equal(2, AiUsageRuns.LastForecasts(rows).Count);
        // Diğer türlerde satırdaki maçlar sayılır.
        Assert.All(runs.Where(x => x.Purpose == "Absences"), x => Assert.Equal(1, x.Fixtures));
    }

    [Fact]
    public void Build_SplitsBatch_WhenGapExceedsLimit_AndKeepsSingleCallsSeparate()
    {
        var rows = new[]
        {
            Row(Day.AddSeconds(10), 1), Row(Day.AddSeconds(30), 2),
            Row(Day.AddMinutes(30), 3), Row(Day.AddMinutes(30).AddSeconds(20), 4),
            Row(Day.AddHours(12), 5)
        };

        var runs = AiUsageRuns.Build(rows, Gap, 100);

        // En yeni önce: tekil, ikinci parça, ilk parça.
        Assert.Equal(ExpectedCallCounts, runs.Select(x => x.Calls));
    }

    [Fact]
    public void Build_KeepsParallelCallsTogether_AndSeparatesPurposeAndModel()
    {
        var rows = new[]
        {
            Row(Day.AddSeconds(20), 1, seconds: 20), Row(Day.AddSeconds(25), 2, seconds: 20), // Örtüşen (paralel) çağrılar
            Row(Day.AddSeconds(30), 3, purpose: "Absences"),
            Row(Day.AddSeconds(31), 4, model: "other")
        };

        var runs = AiUsageRuns.Build(rows, Gap, 100);

        Assert.Equal(3, runs.Count);
        Assert.Equal(2, runs.Single(x => x.Purpose == "Forecast" && x.Model == "m").Calls);
        Assert.Equal(1, runs.Single(x => x.Purpose == "Absences").SearchQueries);
    }

    [Fact]
    public void Build_LimitsRows_NewestFirst()
    {
        var rows = Enumerable.Range(0, 5).Select(i => Row(Day.AddHours(i * 2), i)).ToList();

        var runs = AiUsageRuns.Build(rows, Gap, 2);

        Assert.Equal(2, runs.Count);
        Assert.True(runs[0].End > runs[1].End);
        Assert.Equal(Day.AddHours(8), runs[0].End.DateTime);
    }

    // "Bana Sor": genel sorunun maçı yoktur (0), maç sayısına girmez.
    [Fact]
    public void Build_DoesNotCountQuestionsWithoutAMatch()
    {
        var run = Assert.Single(AiUsageRuns.Build([Row(Day, 0, purpose: "Ask"), Row(Day.AddSeconds(20), 7, purpose: "Ask")], Gap, 100));

        Assert.Equal((2, 1), (run.Calls, run.Fixtures));
    }
}
