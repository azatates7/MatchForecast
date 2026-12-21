using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Oran hareketi: maç öncesi yenilemede (resmi 11 açıklanınca) güncel ortalama oran, önceki tahminin oranıyla karşılaştırılır.
 * - İlk oran korunur: önceki tahminde zaten hareket varsa onun From / FromAt değeri taşınır (gece oranı, ikinci yenilemede de başlangıç olur).
 * - Değişim OddsMinChange'den küçükse satır yazılmaz; hiç değişen yoksa Movement null kalır.
 * Ek API isteği gerektirmez: önceki oran kayıtlı tahminden, güncel oran yenilemenin kendi oran çağrısından gelir.
 */
public static class OddsMovement
{
    public const double OddsMinChange = 0.02;

    public static MarketComparison? Apply(MarketComparison? current, MarketComparison? previous, DateTimeOffset previousAt)
    {
        if (current is null || previous is null)
            return current;

        var moves = new List<OddsMove>();
        foreach (var line in current.Lines)
        {
            var before = previous.Lines.FirstOrDefault(l => l.Key == line.Key);
            if (before is null)
                continue;

            var start = previous.Movement?.FirstOrDefault(m => m.Key == line.Key);
            var from = start?.From ?? before.AverageOdd;
            var at = start?.FromAt ?? previousAt;
            if (Math.Abs(line.AverageOdd - from) >= OddsMinChange)
                moves.Add(new OddsMove(line.Key, from, line.AverageOdd, at));
        }

        return moves.Count == 0 ? current : current with { Movement = moves };
    }
}