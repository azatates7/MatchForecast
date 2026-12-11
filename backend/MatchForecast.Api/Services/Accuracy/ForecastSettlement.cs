using System.Text.Json;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Accuracy;

/*
 * Bitmiş maçta kayıtlı tahminin seçenek seçenek sonucu (MatchSettlementResponse). Seçenekler isabet raporuyla aynı kuralla
 * (PredictionSettler) değerlendirilir; ekrandaki "7/8 tuttu" ile rapordaki sayım tutarlıdır.
 * - Sonuç önce match_results'tan okunur (sarı kart dahil; maçtan ~2,5 saat sonra toplanır). Henüz yoksa ve maç normal
 *   sürede bittiyse (FT) maç bilgisindeki skorla değerlendirilir; sarı kart seçenekleri o zamana kadar "bekliyor" (null) kalır.
 *   Uzatmaya giden maçta (AET/PEN) maç bilgisindeki skor uzatmayı içerdiği için kayıt beklenir.
 */
public static class ForecastSettlement
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static async Task<MatchSettlementResponse?> LoadAsync(AppDbContext db, MatchSummary match, CancellationToken ct)
    {
        var json = await db.Forecasts.AsNoTracking().Where(f => f.FixtureId == match.Id).Select(f => f.ResultJson).FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(json))
            return null;

        ForecastResult? forecast;
        try
        {
            forecast = JsonSerializer.Deserialize<ForecastResult>(json, JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
        if (forecast is null)
            return null;

        var result = await db.MatchResults.AsNoTracking().FirstOrDefaultAsync(r => r.FixtureId == match.Id, ct) ?? FromMatch(match);

        return result is null ? null : Build(forecast, result);
    }

    // Kayıt yokken maç bilgisinden geçici sonuç (yalnızca normal sürede biten maç; sarı kart bilinmez).
    public static MatchResult? FromMatch(MatchSummary match) =>
        string.Equals(match.Status, "FT", StringComparison.OrdinalIgnoreCase) && match.HomeGoals is { } h && match.AwayGoals is { } a
            ? new MatchResult
            {
                FixtureId = match.Id, Status = match.Status, HomeGoals = h, AwayGoals = a,
                HalfTimeHomeGoals = match.HalftimeHome, HalfTimeAwayGoals = match.HalftimeAway
            }
            : null;

    public static MatchSettlementResponse? Build(ForecastResult forecast, MatchResult result)
    {
        if (result.HomeGoals is not { } home || result.AwayGoals is not { } away)
            return null;

        var picks = forecast.Predictions
            .OrderBy(p => p.Rank)
            .Select(p => new SettledPick(p.Rank, p.Label, p.Market, p.Selection, p.Confidence, PredictionSettler.Settle(p.Market, p.Selection, result)))
            .ToList();
        decimal? Expected(StatMetric metric) => forecast.Stats.FirstOrDefault(s => s.Metric == metric)?.Expected;

        return new MatchSettlementResponse(
            forecast.Match.Id, home, away, result.HalfTimeHomeGoals, result.HalfTimeAwayGoals,
            forecast.GeneratedAt, forecast.GeneratedAt <= forecast.Match.Kickoff, forecast.Lineups?.Count >= 2,
            Expected(StatMetric.HomeGoals), Expected(StatMetric.AwayGoals),
            picks, picks.Count(p => p.Hit == true), picks.Count(p => p.Hit is not null));
    }
}