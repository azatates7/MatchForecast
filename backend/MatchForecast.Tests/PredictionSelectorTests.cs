using MatchForecast.Api.Options;
using MatchForecast.Api.Services;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatchForecast.Tests;

// ProjectionBuilder (doğrulama) ve PredictionSelector (seçim) birlikte test edilir; ikisi de saf fonksiyondur.
public class PredictionSelectorTests
{
    // Beklenen ilk 5 seçim test ediliyor; varsayılan PredictionCount (10) değişse de testler etkilenmesin.
    private static readonly ForecastOptions DefaultOptions = new() { PredictionCount = 5 };

    private static AiStatsResponse Sample(double? home = 1.6, double? away = 1.0, double? firstHalf = 1.1,
        double? corners = 10.2, double? yellow = 4.6, double? red = 0.2) =>
        new("Dengeli maç.", "Balanced match.",
            new AiMetric(home, "Ev sahibi içeride etkili.", "Strong at home."),
            new AiMetric(away, "Deplasman hücumu zayıf.", "Weak away attack."),
            new AiMetric(firstHalf, "İlk yarı temkinli."),
            new AiMetric(corners, "Kanat oyunu."),
            new AiMetric(yellow, "Sert maç."),
            new AiMetric(red, "Lig ortalaması."));

    private static MatchProjection Build(AiStatsResponse ai, ForecastOptions? opt = null) =>
        ProjectionBuilder.Build(ai, opt ?? DefaultOptions, NullLogger.Instance);

    [Fact]
    public void Build_Throws_WhenGoalExpectationMissing()
    {
        Assert.Throws<ForecastException>(() => Build(Sample(home: null)));
    }

    [Fact]
    public void Build_SkipsOptionalMetric_WhenMissing()
    {
        var projection = Build(Sample(corners: null));

        Assert.DoesNotContain(projection.Stats, s => s.Metric == StatMetric.Corners);
        Assert.Contains(projection.Stats, s => s.Metric == StatMetric.TotalGoals);
    }

    [Fact]
    public void Build_ClampsInvalidValues()
    {
        var projection = Build(Sample(away: -1, firstHalf: 3.5, corners: 40));

        Assert.Equal(0, projection.Lambdas[StatMetric.AwayGoals]);
        Assert.Equal(20, projection.Lambdas[StatMetric.Corners]);
        // İlk yarı golü toplam gol beklentisini (1.6 + 0) geçemez.
        Assert.Equal(1.6, projection.Lambdas[StatMetric.FirstHalfGoals]);
    }

    [Fact]
    public void Build_ComputesTotalGoals_AndConsistentPercentages()
    {
        var projection = Build(Sample());

        var total = projection.Stats.Single(s => s.Metric == StatMetric.TotalGoals);
        Assert.Equal(2.6m, total.Expected);
        Assert.Equal(1, total.RangeMin);
        Assert.Equal(5, total.RangeMax);
        Assert.All(total.Lines, l => Assert.Equal(100, l.Over + l.Under));

        var o = projection.Outcomes;
        Assert.Equal(100, o.Home + o.Draw + o.Away);
        Assert.Equal(100, o.FirstHalfHome!.Value + o.FirstHalfDraw!.Value + o.FirstHalfAway!.Value);
    }

    [Fact]
    public void Build_SecondHalfGoals_IsTotalMinusFirstHalf()
    {
        var projection = Build(Sample());

        Assert.Equal(1.5, projection.Lambdas[StatMetric.SecondHalfGoals]);
        var sh = projection.Stats.Single(s => s.Metric == StatMetric.SecondHalfGoals);
        Assert.Equal(76, sh.Lines.Single(l => l.Line == 0.5m).Over);
        Assert.Contains("ilk yarı", sh.Reasoning.Tr);
    }

    [Fact]
    public void Build_SecondHalfGoals_SkippedWithoutFirstHalf()
    {
        var projection = Build(Sample(firstHalf: null));

        Assert.DoesNotContain(projection.Stats, s => s.Metric == StatMetric.SecondHalfGoals);
    }

    [Fact]
    public void Build_Penalties_GivesYesProbability()
    {
        var ai = Sample() with { Penalties = new AiMetric(0.3, "Hakem sık penaltı veriyor.") };
        var projection = Build(ai);

        // P(en az bir penaltı) = 1 − e^−0,3 ≈ %26
        Assert.Equal(26, projection.Outcomes.PenaltyYes);
        var penalties = projection.Stats.Single(s => s.Metric == StatMetric.Penalties);
        Assert.Equal(26, penalties.Lines.Single().Over);
    }

    [Fact]
    public void Build_Penalties_MissingMetric_LeavesOutcomeNull()
    {
        var projection = Build(Sample());

        Assert.Null(projection.Outcomes.PenaltyYes);
        Assert.DoesNotContain(projection.Stats, s => s.Metric == StatMetric.Penalties);
    }

    [Fact]
    public void Select_NeverPicksPenalties()
    {
        var ai = Sample() with { Penalties = new AiMetric(0.05, "-") };
        var picks = PredictionSelector.Select(Build(ai), new ForecastOptions { MinPickProbability = 0, MaxPickProbability = 100, PredictionCount = 30 });

        Assert.DoesNotContain(picks, p => p.Market.Contains("Penalt"));
    }

    [Fact]
    public void Build_CornersHaveNoLines()
    {
        var corners = Build(Sample()).Stats.Single(s => s.Metric == StatMetric.Corners);

        Assert.Empty(corners.Lines);
        Assert.Equal(10.2m, corners.Expected);
    }

    [Fact]
    public void Select_ReturnsExpectedPicks_ForSampleMatch()
    {
        var picks = PredictionSelector.Select(Build(Sample()), DefaultOptions);

        // Dixon-Coles (rho -0,10) beraberliği artırdığı için ÇŞ 1X 76 => 78; toplam golde 1.5 Üst ile 3.5 Alt eşit (%74), aynı gruptan yalnızca biri seçilir. İkinci yarı beklentisi 2,6 − 1,1 = 1,5 => 2Y 0.5 Üst %76.
        Assert.Equal(new[] { "Ev 0.5 Üst", "ÇŞ 1X", "2Y 0.5 Üst", "1.5 Üst", "Dep 1.5 Alt" }, picks.Select(p => p.Label.Tr));
        Assert.Equal(new[] { 80, 78, 76, 74, 74 }, picks.Select(p => p.Confidence));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, picks.Select(p => p.Rank));
    }

    [Fact]
    public void Select_TakesAtMostOnePerGroup()
    {
        var picks = PredictionSelector.Select(Build(Sample()), DefaultOptions);

        var groups = picks.Select(p => ForecastCatalog.Options.Single(o => o.Market == p.Market && o.Selection == p.Selection).Group);
        Assert.Equal(picks.Count, groups.Distinct().Count());
    }

    [Fact]
    public void Select_NeverPicksCornersOrRedCards()
    {
        var picks = PredictionSelector.Select(Build(Sample(corners: 12, red: 0.05)), new ForecastOptions { MinPickProbability = 0, MaxPickProbability = 100 });

        Assert.DoesNotContain(picks, p => p.Market.Contains("Corner") || p.Market.Contains("Red"));
    }

    [Fact]
    public void Select_FillsOutsideBand_WhenBandHasTooFewOptions()
    {
        // %99-%100 bandına hiçbir seçenek girmez; liste yine de banda en yakın seçeneklerle 5'e tamamlanır.
        var picks = PredictionSelector.Select(Build(Sample()), new ForecastOptions { PredictionCount = 5, MinPickProbability = 99, MaxPickProbability = 100 });

        Assert.Equal(5, picks.Count);
        Assert.Equal("Ev 0.5 Üst", picks[0].Label.Tr);
    }

    [Fact]
    public void Select_NeverListsOptionsAt50PercentOrBelow_EvenWhenListIsShort()
    {
        // Bant boş ve 20 seçenek isteniyor: tamamlama aşaması bile %50 ve altını almaz, liste kısa kalır.
        var picks = PredictionSelector.Select(Build(Sample()), new ForecastOptions { PredictionCount = 20, MinPickProbability = 99, MaxPickProbability = 100 });

        Assert.NotEmpty(picks);
        Assert.All(picks, p => Assert.True(p.Confidence > 50, $"{p.Label.Tr} %{p.Confidence}"));
        Assert.True(picks.Count < 20);
    }

    [Fact]
    public void Select_UsesMetricReasoning()
    {
        var picks = PredictionSelector.Select(Build(Sample()), DefaultOptions);

        Assert.Equal("Ev sahibi içeride etkili.", picks.Single(p => p.Label.Tr == "Ev 0.5 Üst").Reasoning.Tr);
        Assert.Equal("Ev sahibi içeride etkili. Deplasman hücumu zayıf.", picks.Single(p => p.Label.Tr == "ÇŞ 1X").Reasoning.Tr);
    }

    // "İY gol olur / olmaz" ayrı grupta: İY 1.5 alt/üst ile birlikte seçilebilir (önceden aynı gruptaydı).
    [Fact]
    public void Select_FirstHalfGoal_IsSeparateFromFirstHalfLines()
    {
        var picks = PredictionSelector.Select(Build(Sample()), new ForecastOptions { MinPickProbability = 0, MaxPickProbability = 100, PredictionCount = 30 });

        var goal = picks.Single(p => p.Label.Tr == "İY gol olur");
        Assert.Contains(picks, p => p.Label.Tr == "İY 1.5 Alt");
        Assert.Equal(("Goals Over/Under First Half", "Over 0.5", "HT goal: Yes"), (goal.Market, goal.Selection, goal.Label.En));
        Assert.DoesNotContain(picks, p => p.Label.Tr == "İY 0.5 Üst");
    }

    // Karşılıklı gol yalnızca %52 ve üzerindeyse listeye girer (Forecast:BttsMinProbability); diğer seçenekler %51'de kalabilir.
    [Theory]
    [InlineData(1.6, 1.0)]
    [InlineData(1.5, 1.3)]
    [InlineData(1.8, 1.4)]
    [InlineData(1.2, 0.6)]
    public void Select_BothTeamsScore_RequiresMinimum(double home, double away)
    {
        var opt = new ForecastOptions { MinPickProbability = 0, MaxPickProbability = 100, PredictionCount = 30 };
        var picks = PredictionSelector.Select(Build(Sample(home, away, firstHalf: 1.0)), opt);

        Assert.All(picks.Where(p => p.Market == "Both Teams Score"), p => Assert.True(p.Confidence >= 52, $"{p.Label.Tr} %{p.Confidence}"));
        var loose = PredictionSelector.Select(Build(Sample(home, away, firstHalf: 1.0)), new ForecastOptions { MinPickProbability = 0, MaxPickProbability = 100, PredictionCount = 30, BttsMinProbability = 0 });
        Assert.All(loose.Where(p => p.Market == "Both Teams Score"), p => Assert.True(p.Confidence >= opt.MinShownProbability));
    }
}