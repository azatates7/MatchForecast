using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * İkinci yarı analizinin hesabı. Model ikinci yarının beklenen değerlerini verir (SecondHalfPrompt); burada:
 * - Gol: Dixon-Coles skor tablosu (ForecastOptions.DixonColesRho) ikinci yarı için kurulur. İkinci yarı gol olasılıkları
 *   doğrudan bu tablodan; maç sonu olasılıkları her hücreye ilk yarı skoru eklenerek hesaplanır.
 * - Sonraki gol: ikinci yarıda hiç gol olmaması tablodaki 0-0; gol olursa sahibinin payı λ_ev / (λ_ev + λ_dep).
 * - Korner ve sarı kart: maç öncesi analizdeki gibi negatif binom; çizgi beklentiye en yakın x.5 (ör. 4.6 → 4.5).
 * Değerler makul aralığa sıkıştırılır (model uç değer yazarsa tablo bozulmasın).
 */
public static class SecondHalfBuilder
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public sealed record AiResponse(double? HomeGoals, double? AwayGoals, double? Corners, double? YellowCards, string? Summary, string? SummaryEn);

    // Model ```json bloğu ya da ön metin eklerse ilk { ... son } aralığı alınır. Gol beklentisi yoksa JsonException.
    public static AiResponse Parse(string raw)
    {
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new JsonException("Second-half response has no JSON object.");

        var response = JsonSerializer.Deserialize<AiResponse>(raw[start..(end + 1)], JsonOpts) ?? throw new JsonException("Empty second-half response.");
        if (response.HomeGoals is null || response.AwayGoals is null)
            throw new JsonException("Second-half response has no goal expectations.");

        return response;
    }

    public static SecondHalfForecast Build(AiResponse ai, int htHome, int htAway, MatchStatistics? firstHalf, ForecastOptions opt, DateTimeOffset now)
    {
        var maxGoals = Math.Max(0.5, opt.MaxTeamGoals / 2);
        var home = Math.Clamp(ai.HomeGoals ?? 0, 0.05, maxGoals);
        var away = Math.Clamp(ai.AwayGoals ?? 0, 0.05, maxGoals);
        var corners = Math.Clamp(ai.Corners ?? 5, 0.5, opt.MaxCorners / 2);
        var yellow = Math.Clamp(ai.YellowCards ?? 2.5, 0.2, opt.MaxYellowCards / 2);

        var matrix = new ScoreMatrix(home, away, opt.DixonColesRho);
        var cells = matrix.Cells().ToList();
        var total = matrix.Total();

        double finalHome = 0, finalDraw = 0, finalAway = 0, btts = 0;
        foreach (var (h, a, p) in cells)
        {
            int fh = htHome + h, fa = htAway + a;
            if (fh > fa)
                finalHome += p;
            else if (fh == fa)
                finalDraw += p;
            else
                finalAway += p;

            if (fh > 0 && fa > 0)
                btts += p;
        }

        var likely = cells.OrderByDescending(c => c.P).ThenBy(c => c.Home + c.Away).Take(3)
            .Select(c => new ScoreChance(htHome + c.Home, htAway + c.Away, Pct(c.P))).ToList();

        var noGoal = cells.Where(c => c.Home == 0 && c.Away == 0).Sum(c => c.P);
        var homeShare = home / (home + away);

        var cornersLine = Line(corners);
        var yellowLine = Line(yellow);

        return new SecondHalfForecast(
            now, htHome, htAway,
            Math.Round(home, 2), Math.Round(away, 2),
            Pct(total.Over(0.5m)), Pct(total.Over(1.5m)),
            Pct(finalHome), Pct(finalDraw), Pct(finalAway), Pct(btts),
            likely,
            Pct((1 - noGoal) * homeShare), Pct((1 - noGoal) * (1 - homeShare)), Pct(noGoal),
            Math.Round(corners, 1), cornersLine, Pct(CountDistribution.NegativeBinomial(corners, opt.CornersDispersion).Over(cornersLine)),
            Math.Round(yellow, 1), yellowLine, Pct(CountDistribution.NegativeBinomial(yellow, opt.YellowCardsDispersion).Over(yellowLine)),
            LocalizedText.Of(ai.Summary, ai.SummaryEn),
            firstHalf);
    }

    // Beklentinin tam kısmının yarım üstü (en az 0.5): 4.6 → 4.5, 4.1 → 4.5, 0.3 → 0.5. Böylece "üst" olasılığı ~%50 civarı kalır.
    public static decimal Line(double expected) => Math.Max(0.5m, (decimal)Math.Floor(expected) + 0.5m);

    private static int Pct(double p) => (int)Math.Round(Math.Clamp(p, 0, 1) * 100);
}