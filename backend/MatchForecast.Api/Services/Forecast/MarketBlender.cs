using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Model olasılıklarını bahis piyasasıyla karşılaştırır ve harmanlar: harman = (1 - w) × model + w × piyasa (w = Forecast:MarketWeight). 1X2'de iki taraf da toplamı 1 olan dağılım olduğu için harman da toplamı 1 olur.
 * Maç sonu pazarları şimdilik yalnızca gösterilir (admin). İlk yarı sonucu (İY 1/X/2) ise tahmine uygulanır (BlendFirstHalf):
 * model ilk yarıyı tek bir AI gol beklentisinden türetir (maç sonu payıyla bölünür); piyasa ilk yarıyı ayrıca fiyatlar.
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
        Add(lines, "fhHome", projection.FirstHalf?.Home, odds.FirstHalfHome, weight);
        Add(lines, "fhDraw", projection.FirstHalf?.Draw, odds.FirstHalfDraw, weight);
        Add(lines, "fhAway", projection.FirstHalf?.Away, odds.FirstHalfAway, weight);

        return lines.Count == 0 ? null : new MarketComparison(odds.Bookmakers, (int)Math.Round(weight * 100), lines);
    }

    /*
     * İlk yarı 1/X/2'yi piyasayla harmanlar ve projeksiyona yazar (tahmin seçimi ve ekrandaki İY yüzdeleri bununla yapılır).
     * Piyasada üç seçeneğin de oranı yoksa ya da modelde ilk yarı yoksa projeksiyon değişmez. İlk yarı gol dağılımı ve
     * muhtemel İY skorları modelden kalır (piyasa yalnızca sonucu fiyatlar).
     */
    public static MatchProjection BlendFirstHalf(MatchProjection projection, MarketOdds? odds, double weight)
    {
        if (projection.FirstHalf is not { } model || odds is not { FirstHalfHome: { } h, FirstHalfDraw: { } d, FirstHalfAway: { } a } || weight <= 0)
            return projection;

        double Mix(double m, MarketPrice p) => (1 - weight) * m + weight * p.Probability;
        var (home, draw, away) = (Mix(model.Home, h), Mix(model.Draw, d), Mix(model.Away, a));
        var total = home + draw + away;
        var blended = (home / total, draw / total, away / total);
        var (ph, pd, pa) = PoissonMath.ToPercents(blended);

        return projection with
        {
            FirstHalf = blended,
            Outcomes = projection.Outcomes with { FirstHalfHome = ph, FirstHalfDraw = pd, FirstHalfAway = pa }
        };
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