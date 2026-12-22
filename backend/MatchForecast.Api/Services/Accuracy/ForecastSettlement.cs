using System.Text.Json;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Accuracy;

/*
 * Bitmiş maçta kayıtlı tahminin seçenek seçenek sonucu (MatchSettlementResponse). Seçenekler isabet raporuyla aynı kuralla (PredictionSettler) değerlendirilir; ekrandaki "7/8 tuttu" ile rapordaki sayım tutarlıdır.
 * - Sonuç önce match_results'tan okunur (sarı kart dahil; maçtan ~2,5 saat sonra toplanır). Henüz yoksa ve maç normal sürede bittiyse (FT) maç bilgisindeki skorla değerlendirilir; sarı kart seçenekleri o zamana kadar "bekliyor" (null) kalır.
 *   Uzatmaya giden maçta (AET/PEN) maç bilgisindeki skor uzatmayı içerdiği için kayıt beklenir.
 */
public static class ForecastSettlement
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static async Task<MatchSettlementResponse?> LoadAsync(AppDbContext db, MatchSummary match, CancellationToken cancellationToken)
    {
        var forecast = await ReadForecastAsync(db, match.Id, cancellationToken);
        if (forecast is null)
            return null;

        // Ertelenen maçın satırı ("PST") kesin değildir: maç sonradan oynandıysa güncel maç bilgisi kullanılır.
        var saved = await db.MatchResults.AsNoTracking().FirstOrDefaultAsync(r => r.FixtureId == match.Id, cancellationToken);
        var result = saved is not null && ResultSettlementWorker.IsSettled(saved) ? saved : FromMatch(match);

        return result is null ? null : Build(forecast, result);
    }

    /// <summary>
    /// Sonucu match_results'a kaydedilmiş maçın tahmin sonucu; maç bilgisi (API-Football) istenmez.
    /// </summary>
    /// <remarks>
    /// Giriş ekranındaki "son değerlendirilen maç" için: isabet listesindeki maçların sonucu zaten kayıtlıdır.
    /// </remarks>
    /// <param name="db">Veritabanı.</param>
    /// <param name="fixtureId">Fikstür numarası.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Tahmin sonucu; tahmin ya da kayıtlı sonuç yoksa null.</returns>
    public static async Task<MatchSettlementResponse?> LoadSettledAsync(AppDbContext db, int fixtureId, CancellationToken cancellationToken)
    {
        var forecast = await ReadForecastAsync(db, fixtureId, cancellationToken);
        if (forecast is null)
            return null;

        var result = await db.MatchResults.AsNoTracking().FirstOrDefaultAsync(r => r.FixtureId == fixtureId, cancellationToken);

        return result is null ? null : Build(forecast, result);
    }

    // Kayıtlı tahmin (forecasts.result_json); yoksa ya da okunamıyorsa null.
    private static async Task<ForecastResult?> ReadForecastAsync(AppDbContext db, int fixtureId, CancellationToken cancellationToken)
    {
        var json = await db.Forecasts.AsNoTracking().Where(f => f.FixtureId == fixtureId).Select(f => f.ResultJson).FirstOrDefaultAsync(cancellationToken);
        if (string.IsNullOrEmpty(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<ForecastResult>(TeamNames.Fix(json), JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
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
            forecast.GeneratedAt, forecast.GeneratedAt.AddHours(-1) <= forecast.Match.Kickoff, forecast.Lineups?.Count >= 2,
            Expected(StatMetric.HomeGoals), Expected(StatMetric.AwayGoals),
            picks, picks.Count(p => p.Hit == true), picks.Count(p => p.Hit is not null),
            FirstHalfOutcome(forecast.Outcomes, result),
            Outcome(forecast.Outcomes.Home, forecast.Outcomes.Draw, forecast.Outcomes.Away, home, away, forecast.Outcomes.LikelyScores));
    }

    private static SettledOutcome? FirstHalfOutcome(OutcomeProbabilities o, MatchResult result)
    {
        if (o.FirstHalfHome is not { } home || o.FirstHalfDraw is not { } draw || o.FirstHalfAway is not { } away)
            return null;

        return Outcome(home, draw, away, result.HalfTimeHomeGoals, result.HalfTimeAwayGoals, o.LikelyFirstHalfScores);
    }

    /*
     * 1-X-2'nin en olası sonucu ve tutup tutmadığı. Eşitlikte ev sahibi, sonra deplasman önce (frontend periodSummaries ile aynı kural: ekrandaki öne çıkan tahmin kartında yazan sonuç). Skor yoksa Hit null.
     * Beklenen skor: en olası skorlardan sonuçla uyumlu ilki, yoksa en olası skor (karttaki "Muhtemel Skor" ile aynı).
     */
    private static SettledOutcome Outcome(int home, int draw, int away, int? homeGoals, int? awayGoals, IReadOnlyList<ScoreChance>? scores)
    {
        var (outcome, probability) = home >= draw && home >= away ? ("home", home)
            : away > draw ? ("away", away)
            : ("draw", draw);
        var score = scores?.FirstOrDefault(s => Result(s.Home, s.Away) == outcome) ?? (scores is { Count: > 0 } ? scores[0] : null);
        var scoreText = score is null ? null : $"{score.Home}-{score.Away}";
        if (homeGoals is not { } h || awayGoals is not { } a)
            return new SettledOutcome(outcome, probability, null, scoreText);

        return new SettledOutcome(outcome, probability, outcome == Result(h, a), scoreText);
    }

    private static string Result(int home, int away) => home > away ? "home" : home < away ? "away" : "draw";
}