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

    // Yalnızca 8 numaralı şirketin oranları ham olarak ayrılır; diğer şirket ortalamaya girer.
    [Fact]
    public void Parse_KeepsBet365OddsSeparately()
    {
        var other = Bookmaker("2.40", "3.00", "3.00").Replace("\"id\": 8, \"name\": \"Bet365\"", "\"id\": 6, \"name\": \"Bwin\"");

        var odds = MarketOddsParser.Parse(Response(Bookmaker("2.00", "3.50", "3.80", over: "1.90", under: "1.95"), other));

        Assert.Equal((2.0, 3.5, 3.8, 1.9, 1.95), (odds.Bet365!.Home, odds.Bet365.Draw, odds.Bet365.Away, odds.Bet365.Over25, odds.Bet365.Under25));
        Assert.Null(odds.Bet365.BttsYes);
        Assert.Equal(2.2, odds.Home!.AverageOdd);
        Assert.Null(MarketOddsParser.Parse(Response(other)).Bet365);
    }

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

    [Fact]
    public void Parse_ReadsFirstHalfWinner()
    {
        var bookmaker = """
            { "id": 8, "bets": [
              { "id": 1, "values": [ { "value": "Home", "odd": "2.00" }, { "value": "Draw", "odd": "4.00" }, { "value": "Away", "odd": "4.00" } ] },
              { "id": 13, "values": [ { "value": "Home", "odd": "3.00" }, { "value": "Draw", "odd": "2.00" }, { "value": "Away", "odd": "6.00" } ] } ] }
            """;

        var odds = MarketOddsParser.Parse(Response(bookmaker));

        // 1/3 + 1/2 + 1/6 = 1 (marjsız)
        Assert.Equal(1.0 / 3, odds.FirstHalfHome!.Probability, 6);
        Assert.Equal(0.5, odds.FirstHalfDraw!.Probability, 6);
        Assert.Equal(1.0 / 6, odds.FirstHalfAway!.Probability, 6);
    }

    // İY 1/X/2 piyasayla harmanlanır; yüzdeler toplamı 100, gol dağılımı değişmez. Oran yoksa projeksiyon aynı kalır.
    [Fact]
    public void BlendFirstHalf_MixesWithMarket_AndUpdatesPercents()
    {
        var projection = Projection();
        var model = projection.FirstHalf!.Value;
        var odds = new MarketOdds(5, null, null, null, null, null,
            new MarketPrice(0.30, 3.3), new MarketPrice(0.45, 2.2), new MarketPrice(0.25, 4.0));

        var blended = MarketBlender.BlendFirstHalf(projection, odds, 0.5);

        Assert.Equal((model.Home + 0.30) / 2, blended.FirstHalf!.Value.Home, 6);
        Assert.Equal((model.Draw + 0.45) / 2, blended.FirstHalf!.Value.Draw, 6);
        Assert.Equal(100, blended.Outcomes.FirstHalfHome!.Value + blended.Outcomes.FirstHalfDraw!.Value + blended.Outcomes.FirstHalfAway!.Value);
        Assert.Same(projection.Distributions, blended.Distributions);
        Assert.Same(projection, MarketBlender.BlendFirstHalf(projection, new MarketOdds(5, null, null, null, null, null), 0.5));
    }
}