using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Oran ayrıştırma (MarketOddsParser) ve model–piyasa harmanı (MarketBlender).
public class MarketComparisonTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private static string Bookmaker(string home, string draw, string away, string? over = null, string? under = null)
    {
        var bets = "{ \"id\": 1, \"name\": \"Match Winner\", \"values\": [ "
                   + $"{{ \"value\": \"Home\", \"odd\": \"{home}\" }}, {{ \"value\": \"Draw\", \"odd\": \"{draw}\" }}, {{ \"value\": \"Away\", \"odd\": \"{away}\" }} ] }}";
        if (over is not null)
            bets += ", { \"id\": 5, \"name\": \"Goals Over/Under\", \"values\": [ { \"value\": \"Over 1.5\", \"odd\": \"1.20\" }, "
                    + $"{{ \"value\": \"Over 2.5\", \"odd\": \"{over}\" }}, {{ \"value\": \"Under 2.5\", \"odd\": \"{under}\" }} ] }}";
        return "{ \"id\": 8, \"name\": \"Bet365\", \"bets\": [ " + bets + " ] }";
    }

    private static JsonElement Response(params string[] bookmakers) =>
        Json("{ \"response\": [ { \"bookmakers\": [ " + string.Join(",", bookmakers) + " ] } ] }");

    [Fact]
    public void Parse_RemovesMargin_AndAveragesBookmakers()
    {
        // 1/2 + 1/4 + 1/4 = 1 (marjsız) ve 1/1.8 + 1/3.6 + 1/3.6 = 1.111 (marjlı); ikisi de 0.5 / 0.25 / 0.25 olur.
        var odds = MarketOddsParser.Parse(Response(Bookmaker("2.00", "4.00", "4.00"), Bookmaker("1.80", "3.60", "3.60")));

        Assert.Equal(2, odds.Bookmakers);
        Assert.Equal(0.5, odds.Home!.Probability, 6);
        Assert.Equal(0.25, odds.Draw!.Probability, 6);
        Assert.Equal(0.25, odds.Away!.Probability, 6);
        Assert.Equal(1.9, odds.Home.AverageOdd, 6);
    }

    [Fact]
    public void Parse_ReadsOverUnder25_IgnoringOtherLines()
    {
        var odds = MarketOddsParser.Parse(Response(Bookmaker("2.00", "3.50", "3.80", over: "1.90", under: "1.90")));

        Assert.Equal(0.5, odds.Over25!.Probability, 6);
        Assert.Null(odds.BttsYes);
    }

    [Fact]
    public void Parse_SkipsIncompleteMarket()
    {
        var incomplete = """{ "id": 1, "bets": [ { "id": 1, "values": [ { "value": "Home", "odd": "2.00" }, { "value": "Draw", "odd": "3.40" } ] } ] }""";
        var odds = MarketOddsParser.Parse(Response(incomplete));

        Assert.Equal(0, odds.Bookmakers);
        Assert.Null(odds.Home);
    }

    [Fact]
    public void Parse_EmptyResponse_ReturnsEmpty()
    {
        Assert.Equal(0, MarketOddsParser.Parse(Json("""{ "response": [] }""")).Bookmakers);
    }

    private static MatchProjection Projection() =>
        ProjectionBuilder.Build(new AiStatsResponse("-", "-",
            new AiMetric(1.6, "-"), new AiMetric(1.0, "-"), new AiMetric(1.1, "-"),
            new AiMetric(10, "-"), new AiMetric(4.5, "-"), new AiMetric(0.2, "-")), new ForecastOptions(), NullLogger.Instance);

    [Fact]
    public void Compare_BlendsWithWeight()
    {
        var projection = Projection();
        var odds = new MarketOdds(5, new MarketPrice(0.40, 2.4), new MarketPrice(0.30, 3.2), new MarketPrice(0.30, 3.2), new MarketPrice(0.55, 1.75), null);

        var result = MarketBlender.Compare(projection, odds, weight: 0.5)!;

        Assert.Equal(5, result.Bookmakers);
        Assert.Equal(50, result.MarketWeightPercent);
        var home = Assert.Single(result.Lines, l => l.Key == "home");
        Assert.Equal(40, home.Market);
        var expected = (int)Math.Round((projection.Result.Home * 100 + 40) / 2);
        Assert.InRange(home.Blended, expected - 1, expected + 1);
        Assert.Contains(result.Lines, l => l.Key == "over25");
        Assert.DoesNotContain(result.Lines, l => l.Key == "bttsYes"); // Piyasada KG oranı yoksa satır çıkmaz.
    }

    [Fact]
    public void Compare_WeightZero_KeepsModel()
    {
        var projection = Projection();
        var odds = new MarketOdds(1, new MarketPrice(0.2, 5), new MarketPrice(0.3, 3.3), new MarketPrice(0.5, 2), null, null);

        var home = MarketBlender.Compare(projection, odds, weight: 0)!.Lines.Single(l => l.Key == "home");

        Assert.Equal(home.Model, home.Blended);
    }

    [Fact]
    public void Compare_NoOdds_ReturnsNull()
    {
        Assert.Null(MarketBlender.Compare(Projection(), null, 0.5));
        Assert.Null(MarketBlender.Compare(Projection(), MarketOdds.Empty, 0.5));
    }
}