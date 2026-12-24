using System.Globalization;
using System.Text.Json;
using MatchForecast.Models.Response;

namespace MatchForecast.Infrastructure.ApiFootball;

/// <summary>
/// Bir bahis seçeneğinin piyasa fiyatı (bahis şirketlerinin ortalaması).
/// </summary>
/// <param name="Probability">Marjı çıkarılmış olasılık (0-1), bahis şirketlerinin ortalaması</param>
/// <param name="AverageOdd">Ortalama oran</param>
public sealed record MarketPrice(double Probability, double AverageOdd);

/// <summary>
/// Maçın bahis piyasası oranları (API-Football /odds): seçenek başına olasılık ve ortalama oran.
/// </summary>
/// <param name="Bookmakers">Maç sonucu (1X2) oranı bulunan bahis şirketi sayısı; 0 = oran yok</param>
/// <param name="Home">Maç sonucu ev sahibi kazanır; oran yoksa null.</param>
/// <param name="Draw">Maç sonucu beraberlik; oran yoksa null.</param>
/// <param name="Away">Maç sonucu deplasman kazanır; oran yoksa null.</param>
/// <param name="Over25">2,5 gol üstü; oran yoksa null.</param>
/// <param name="BttsYes">Karşılıklı gol var; oran yoksa null.</param>
/// <param name="FirstHalfHome">İlk yarı sonucu (First Half Winner) ev sahibi; oran yoksa null.</param>
/// <param name="FirstHalfDraw">İlk yarı sonucu beraberlik; oran yoksa null.</param>
/// <param name="FirstHalfAway">İlk yarı sonucu deplasman; oran yoksa null.</param>
/// <param name="Bet365">Bet365'in kendi oranları (yalnızca Admin ucu okur); yoksa ya da eski kayıtta null.</param>
public sealed record MarketOdds(int Bookmakers, MarketPrice? Home, MarketPrice? Draw, MarketPrice? Away, MarketPrice? Over25, MarketPrice? BttsYes,
    MarketPrice? FirstHalfHome = null, MarketPrice? FirstHalfDraw = null, MarketPrice? FirstHalfAway = null, Bet365Odds? Bet365 = null)
{
    public static readonly MarketOdds Empty = new(0, null, null, null, null, null);
}

/*
 * API-Football /odds?fixture={id} cevabını ayrıştırır. Her bahis şirketi için:
 * 1. Oranlar ima edilen olasılığa çevrilir (1 / oran). Toplamları 1'den büyüktür; fark şirketin marjıdır.
 * 2. Aynı pazarın seçenekleri toplamı 1 olacak şekilde orantılı ölçeklenir (marj çıkarılır).
 * Sonra şirketlerin olasılıkları ve oranları ortalanır. Bir pazarın seçeneklerinden biri eksik veya geçersizse o şirketin o pazarı atlanır.
 * Pazarlar: Match Winner (id 1: Home/Draw/Away), Goals Over/Under (id 5: Over 2.5/Under 2.5), Both Teams Score (id 8: Yes/No), First Half Winner (id 13: Home/Draw/Away).
 */
public static class MarketOddsParser
{
    private const int MatchWinnerId = 1;
    private const int OverUnderId = 5;
    private const int BttsId = 8;
    private const int FirstHalfWinnerId = 13;
    private const int Bet365Id = 8;

    public static MarketOdds Parse(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array || response.GetArrayLength() == 0)
            return MarketOdds.Empty;

        if (!response[0].TryGetProperty("bookmakers", out var bookmakers) || bookmakers.ValueKind != JsonValueKind.Array)
            return MarketOdds.Empty;

        var result = new Accumulator(3);
        var over = new Accumulator(2);
        var btts = new Accumulator(2);
        var firstHalf = new Accumulator(3);
        Bet365Odds? bet365 = null;

        foreach (var bookmaker in bookmakers.EnumerateArray())
        {
            if (!bookmaker.TryGetProperty("bets", out var bets) || bets.ValueKind != JsonValueKind.Array)
                continue;

            double[]? winner = null, goals = null, both = null, half = null;
            foreach (var bet in bets.EnumerateArray())
            {
                var id = bet.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt32() : 0;
                if (!bet.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array)
                    continue;

                switch (id)
                {
                    case MatchWinnerId: result.Add(winner = Odds(values, "Home", "Draw", "Away")); break;
                    case OverUnderId: over.Add(goals = Odds(values, "Over 2.5", "Under 2.5")); break;
                    case BttsId: btts.Add(both = Odds(values, "Yes", "No")); break;
                    case FirstHalfWinnerId: firstHalf.Add(half = Odds(values, "Home", "Draw", "Away")); break;
                }
            }

            if (bookmaker.TryGetProperty("id", out var bookmakerId) && bookmakerId.ValueKind == JsonValueKind.Number && bookmakerId.GetInt32() == Bet365Id
                && (winner ?? goals ?? both ?? half) is not null)

                bet365 = new Bet365Odds(winner?[0], winner?[1], winner?[2], goals?[0], goals?[1], both?[0], both?[1], half?[0], half?[1], half?[2],
                    response[0].TryGetProperty("update", out var update) && update.ValueKind == JsonValueKind.String ? update.GetString() : null);
        }

        return new MarketOdds(result.Count, result.Price(0), result.Price(1), result.Price(2), over.Price(0), btts.Price(0),
            firstHalf.Price(0), firstHalf.Price(1), firstHalf.Price(2), bet365);
    }

    // İstenen seçeneklerin oranları, verilen sırayla; biri eksik veya 1'den küçük/eşitse null.
    private static double[]? Odds(JsonElement values, params string[] names)
    {
        var odds = new double[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var match = values.EnumerateArray().FirstOrDefault(v =>
                v.TryGetProperty("value", out var name) && string.Equals(name.ToString(), names[i], StringComparison.OrdinalIgnoreCase));
            if (match.ValueKind != JsonValueKind.Object || !match.TryGetProperty("odd", out var oddEl)
                || !double.TryParse(oddEl.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var odd) || odd <= 1)

                return null;

            odds[i] = odd;
        }

        return odds;
    }

    private sealed class Accumulator(int size)
    {
        private readonly double[] _probability = new double[size];
        private readonly double[] _odd = new double[size];

        public int Count { get; private set; }

        public void Add(double[]? odds)
        {
            if (odds is null)
                return;

            var implied = odds.Select(o => 1 / o).ToArray();
            var total = implied.Sum();
            for (var i = 0; i < odds.Length; i++)
            {
                _probability[i] += implied[i] / total;
                _odd[i] += odds[i];
            }
            Count++;
        }

        public MarketPrice? Price(int index) =>
            Count == 0 ? null : new MarketPrice(_probability[index] / Count, Math.Round(_odd[index] / Count, 2));
    }
}