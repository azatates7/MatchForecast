using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Model olasılıklarını bahis piyasasıyla karşılaştırır ve harmanlar: harman = (1 - w) × model + w × piyasa (w = Forecast:MarketWeight). 1X2'de iki taraf da toplamı 1 olan dağılım olduğu için harman da toplamı 1 olur.
 * Maç sonu: gol beklentileri piyasanın beklentisiyle küçük ağırlıkla karıştırılır (BlendGoals, Forecast:ResultMarketWeight); 1/X/2, alt / üst, KG ve muhtemel skorlar hep aynı beklentiden çıktığı için tutarlı kalır. Karşılaştırma tablosu (Compare) harmanlanmamış modeli gösterir.
 * İlk yarı sonucu (İY 1/X/2) ise tahmine uygulanır (BlendFirstHalf): model ilk yarıyı tek bir AI gol beklentisinden türetir (maç sonu payıyla bölünür); piyasa ilk yarıyı ayrıca fiyatlar.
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

    /// <summary>
    /// Modelin ev / deplasman gol beklentisini piyasanın beklentisiyle (MarketGoals) geometrik olarak karıştırır.
    /// </summary>
    /// <remarks>
    /// İlk yarı golü toplam golle aynı oranda ölçeklenir.
    /// </remarks>
    /// <param name="ai">Modelin (veriye bağlanmış) cevabı.</param>
    /// <param name="odds">Piyasa oranları.</param>
    /// <param name="weight">Piyasanın ağırlığı (0-1).</param>
    /// <param name="rho">Skor tablosu düzeltmesi (Forecast:DixonColesRho).</param>
    /// <returns>Karıştırılmış cevap; maç sonucu oranı yoksa ya da ağırlık 0 ise aynı nesne.</returns>
    public static AiStatsResponse BlendGoals(AiStatsResponse ai, MarketOdds? odds, double weight, double rho)
    {
        if (weight <= 0 || ai.HomeGoals?.Expected is not { } home || ai.AwayGoals?.Expected is not { } away || home <= 0 || away <= 0
            || MarketGoals(odds, rho) is not { } market)

            return ai;

        var w = Math.Min(weight, 1);
        double Mix(double model, double other) => Math.Pow(model, 1 - w) * Math.Pow(other, w);
        var (newHome, newAway) = (Mix(home, market.Home), Mix(away, market.Away));

        return ai with
        {
            HomeGoals = ai.HomeGoals with { Expected = Math.Round(newHome, 2) },
            AwayGoals = ai.AwayGoals with { Expected = Math.Round(newAway, 2) },
            FirstHalfGoals = ai.FirstHalfGoals?.Expected is { } firstHalf
                ? ai.FirstHalfGoals with { Expected = Math.Round(firstHalf * (newHome + newAway) / (home + away), 2) }
                : ai.FirstHalfGoals
        };
    }

    /// <summary>
    /// Piyasa olasılıklarını (1/X/2, varsa 2,5 üst ve KG) en iyi açıklayan ev / deplasman gol beklentisi.
    /// </summary>
    /// <param name="odds">Piyasa oranları.</param>
    /// <param name="rho">Skor tablosu düzeltmesi.</param>
    /// <returns>Gol beklentileri; maç sonucu oranlarından biri yoksa null.</returns>
    public static (double Home, double Away)? MarketGoals(MarketOdds? odds, double rho)
    {
        if (odds is not { Home: { } h, Draw: { } d, Away: { } a })
            return null;

        double Error(double home, double away)
        {
            var scores = new ScoreMatrix(home, away, Math.Clamp(rho, -0.2, 0));
            var result = scores.Outcome();
            double Square(double model, MarketPrice price) => Math.Pow(model - price.Probability, 2);

            return Square(result.Home, h) + Square(result.Draw, d) + Square(result.Away, a)
                + (odds.Over25 is { } over ? Square(scores.Total().Over(2.5m), over) : 0)
                + (odds.BttsYes is { } btts ? Square(scores.BothTeamsScore(), btts) : 0);
        }

        // Adım küçülterek arama: iki bilinmeyen için yeterli ve her zaman aynı sonucu verir.
        var best = (Home: 1.4, Away: 1.2);
        var error = Error(best.Home, best.Away);
        for (var step = 0.4; step > 0.005; step /= 2)
        {
            for (var improved = true; improved;)
            {
                improved = false;
                foreach (var (dh, da) in new[] { (step, 0d), (-step, 0d), (0d, step), (0d, -step), (step, step), (-step, -step), (step, -step), (-step, step) })
                {
                    var next = (Home: best.Home + dh, Away: best.Away + da);
                    if (next.Home is < 0.1 or > 5 || next.Away is < 0.1 or > 5 || Error(next.Home, next.Away) is var e && e >= error)
                        continue;

                    (best, error, improved) = (next, e, true);
                }
            }
        }

        return best;
    }

    /*
     * İlk yarı 1/X/2'yi piyasayla harmanlar ve projeksiyona yazar (tahmin seçimi ve ekrandaki İY yüzdeleri bununla yapılır).
     * Piyasada üç seçeneğin de oranı yoksa ya da modelde ilk yarı yoksa projeksiyon değişmez. İlk yarı gol dağılımı ve muhtemel İY skorları modelden kalır (piyasa yalnızca sonucu fiyatlar).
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