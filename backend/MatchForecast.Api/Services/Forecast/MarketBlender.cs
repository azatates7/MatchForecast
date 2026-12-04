using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Model olasılıklarını bahis piyasasıyla karşılaştırır ve harmanlar: harman = (1 - w) × model + w × piyasa (w = Forecast:MarketWeight). 1X2'de iki taraf da toplamı 1 olan dağılım olduğu için harman da toplamı 1 olur.
 * Şimdilik yalnızca gösterilir (admin); tahmin listesi model olasılıklarıyla seçilmeye devam eder.
 */
public static class MarketBlender
{
    public static MarketComparison? Compare(MatchProjection projection, MarketOdds? odds, double weight)
    {
        if (odds is null || odds.Bookmakers == 0)
            return null;

        var lines = new List<MarketLine>();
        Add(lines, "home", projection.Result.Home, odds.Home, weight);
        Add(lines, "draw", projection.Result.Draw, odds.Draw, weight);
        Add(lines, "away", projection.Result.Away, odds.Away, weight);
        Add(lines, "over25", projection.Over(StatMetric.TotalGoals, 2.5m), odds.Over25, weight);
        Add(lines, "bttsYes", projection.BothTeamsScore, odds.BttsYes, weight);

        return lines.Count == 0 ? null : new MarketComparison(odds.Bookmakers, (int)Math.Round(weight * 100), lines);
    }

    private static void Add(List<MarketLine> lines, string key, double? model, MarketPrice? market, double weight)
    {
        if (model is not { } m || market is null)
            return;
        var blended = (1 - weight) * m + weight * market.Probability;
        lines.Add(new MarketLine(key, Percent(m), Percent(market.Probability), Percent(blended), market.AverageOdd));
    }

    private static int Percent(double p) => (int)Math.Round(p * 100, MidpointRounding.AwayFromZero);
}