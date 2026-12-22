using System.Globalization;
using System.Text.Json;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using Microsoft.EntityFrameworkCore;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Accuracy;

/// <summary>
/// Rapor girdisi: forecasts tablosundaki satırın gereken alanları.
/// </summary>
public sealed record AccuracyForecast(int FixtureId, DateTime Kickoff, string League, string HomeTeam, string AwayTeam, DateTime GeneratedAt, string ResultJson);

/*
 * Seçilen tahmin (Prediction.Market + Selection) gerçekleşti mi ? ForecastCatalog'daki market adlarıyla eşleşir. null: ilk yarı skoru veya sarı kart istatistiği yok ya da bilinmeyen market.
 */
public static class PredictionSettler
{
    public static bool? Settle(string market, string selection, MatchResult r)
    {
        if (r.HomeGoals is not { } h || r.AwayGoals is not { } a)
            return null;

        int? hh = r.HalfTimeHomeGoals, ha = r.HalfTimeAwayGoals;

        return market switch
        {
            "Match Winner" => Winner(selection, h, a),
            "Double Chance" => selection switch
            {
                "Home/Draw" => h >= a,
                "Home/Away" => h != a,
                "Draw/Away" => h <= a,
                _ => null
            },
            "Goals Over/Under" => OverUnder(selection, h + a),
            "Both Teams Score" => selection switch { "Yes" => h > 0 && a > 0, "No" => h == 0 || a == 0, _ => null },
            "First Half Winner" => hh is null || ha is null ? null : Winner(selection, hh.Value, ha.Value),
            "Goals Over/Under First Half" => hh is null || ha is null ? null : OverUnder(selection, hh.Value + ha.Value),
            "Goals Over/Under Second Half" => hh is null || ha is null ? null : OverUnder(selection, h + a - hh.Value - ha.Value),
            "Home Team Goals" => OverUnder(selection, h),
            "Away Team Goals" => OverUnder(selection, a),
            "Yellow Cards Over/Under" => r.HomeYellowCards is { } hy && r.AwayYellowCards is { } ay ? OverUnder(selection, hy + ay) : null,
            _ => null
        };
    }

    private static bool? Winner(string selection, int home, int away) => selection switch
    {
        "Home" => home > away,
        "Draw" => home == away,
        "Away" => home < away,
        _ => null
    };

    // "Over 2.5" / "Under 2.5"; çizgiler hep buçuklu olduğu için eşitlik (iade) durumu yoktur.
    private static bool? OverUnder(string selection, int value)
    {
        var parts = selection.Split(' ', 2);
        if (parts.Length != 2 || !decimal.TryParse(parts[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var line))
            return null;

        return parts[0] switch { "Over" => value > line, "Under" => value < line, _ => null };
    }
}

/*
 * forecasts + match_results satırlarından isabet raporunu hesaplar (saf fonksiyon, veritabanına erişmez).
 * Tahmin JSON'unun yalnızca gereken alanları okunur; eski kayıtlar ve alan eklemeleri raporu bozmaz.
 * Maç başladıktan sonra üretilmiş tahminler de isabet hesabına ve "Son değerlendirilen maçlar" listesine girer. Yalnızca olasılık düzeltmesi (SettledPicks) onları kullanmaz: skoru bilen tahmin maç öncesi olasılıkları kaydırmasın.
 */
public static class AccuracyReportBuilder
{
    private const int RecentCount = 30;

    // Güveni %50'nin altındaki seçenekler isabet hesabına (toplam, pazar, aralık, gün, maç) girmez; ayrıca "bekleyen" de sayılmaz.
    private const int MinPickConfidence = 50;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> VoidStatuses = new(StringComparer.OrdinalIgnoreCase) { "PST", "CANC", "ABD", "AWD", "WO" };
    private static readonly (int From, int To)[] Buckets = [(50, 59), (60, 69), (70, 79), (80, 89), (90, 100)];

    private static readonly Dictionary<string, LocalizedText> MarketLabels = new()
    {
        ["Match Winner"] = new("Maç sonucu", "Match result"),
        ["Double Chance"] = new("Çifte şans", "Double chance"),
        ["Goals Over/Under"] = new("Toplam gol alt/üst", "Total goals over/under"),
        ["Both Teams Score"] = new("Karşılıklı gol", "Both teams to score"),
        ["First Half Winner"] = new("İlk yarı sonucu", "First-half result"),
        ["Goals Over/Under First Half"] = new("İlk yarı gol alt/üst", "First-half goals over/under"),
        ["Goals Over/Under Second Half"] = new("İkinci yarı gol alt/üst", "Second-half goals over/under"),
        ["Home Team Goals"] = new("Ev sahibi gol", "Home team goals"),
        ["Away Team Goals"] = new("Deplasman gol", "Away team goals"),
        ["Yellow Cards Over/Under"] = new("Sarı kart alt/üst", "Yellow cards over/under"),
    };

    private static readonly Dictionary<string, LocalizedText> SourceLabels = new()
    {
        ["result"] = new("Maç sonucu (1X2)", "Match result (1X2)"),
        ["over25"] = new("2,5 üst", "Over 2.5"),
        ["bttsYes"] = new("Karşılıklı gol var", "Both teams to score"),
    };

    private sealed record StoredForecast(
        StoredOutcomes? Outcomes, List<StoredPrediction>? Predictions, StoredAbsences? Absences, StoredMarket? Market = null, string? Version = null);
    private sealed record StoredOutcomes(int Home, int Draw, int Away);
    private sealed record StoredPrediction(string? Market, string? Selection, int Confidence, int? RawConfidence = null, LocalizedText? Label = null);
    private sealed record StoredAbsences(string? State);
    private sealed record StoredMarket(List<StoredLine>? Lines);
    private sealed record StoredLine(string? Key, int Model, int Market, int Blended);

    // Brier: (güven − sonuç)²; sonuç tuttuysa 1, tutmadıysa 0.
    private sealed record Pick(string Market, int Confidence, bool Hit, int RawConfidence)
    {
        public double Brier => Math.Pow(Confidence / 100.0 - (Hit ? 1 : 0), 2);
    }

    // Sources: maçın model / piyasa / harman Brier skorları (anahtar: result, over25, bttsYes); piyasa oranı kaydedilmemişse boş.
    private sealed record Evaluated(
        AccuracyForecast Forecast, MatchResult Result, string Predicted, int PredictedProbability, bool ResultHit,
        double Brier, IReadOnlyList<Pick> Picks, int Unsettled, bool HadAbsences, string Version,
        IReadOnlyDictionary<string, (double Model, double Market, double Blended)> Sources, AccuracyTopPick? TopPick);

    /// <summary>
    /// Sonucu belli, seçilmiş bir tahmin (kalibrasyon girdisi).
    /// </summary>
    /// <param name="Market">Tahmin türü.</param>
    /// <param name="RawConfidence">Kalibrasyondan önceki olasılık (eski kayıtlarda gösterilen güven).</param>
    /// <param name="Hit">Tuttu mu.</param>
    public sealed record SettledPick(string Market, int RawConfidence, bool Hit);

    /// <summary>
    /// Değerlendirilebilen maçların seçilmiş tahminleri ve sonuçları; ertelenen, maç başladıktan sonra üretilen (rapordan farklı olarak) ve karar verilemeyen dışarıda.
    /// </summary>
    /// <param name="forecasts">Tahmin kayıtları</param>
    /// <param name="results">Maç sonuçları (fikstür numarasına göre)</param>
    /// <returns>Seçilmiş tahminler</returns>
    public static IEnumerable<SettledPick> SettledPicks(IReadOnlyList<AccuracyForecast> forecasts, IReadOnlyDictionary<int, MatchResult> results) =>
        Evaluable(forecasts, results).SelectMany(x => Evaluate(x.Forecast, x.Result, x.Stored).Picks)
            .Select(p => new SettledPick(p.Market, p.RawConfidence, p.Hit));

    private static IEnumerable<(AccuracyForecast Forecast, MatchResult Result, StoredForecast Stored)> Evaluable(
        IReadOnlyList<AccuracyForecast> forecasts, IReadOnlyDictionary<int, MatchResult> results)
    {
        foreach (var f in forecasts)
        {
            if (!results.TryGetValue(f.FixtureId, out var r) || VoidStatuses.Contains(r.Status) || r.HomeGoals is null || r.AwayGoals is null)
                continue;

            if ((f.GeneratedAt <= f.Kickoff ? Read(f.ResultJson) : null) is { Outcomes: not null } stored)
                yield return (f, r, stored);
        }
    }

    // Son {days} günde (bugün dahil, başlama saatine göre) başlamış maçların raporu: tahminler ve sonuçlar okunup Build'e verilir.
    // now: sunucu yerel saati (çağıran TimeProvider'dan verir: clock.GetLocalNow().DateTime).
    // recentCount: Recent listesinin uzunluğu (yönetim raporu 30; ana sayfanın sayfalı listesi dönemin bütün maçlarını ister).
    public static async Task<AccuracyReportResponse> LoadAsync(AppDbContext db, int days, DateTime now, CancellationToken cancellationToken, int recentCount = RecentCount)
    {
        var to = DateOnly.FromDateTime(now);
        var from = to.AddDays(1 - days);
        var fromTime = from.ToDateTime(TimeOnly.MinValue);

        var forecasts = await db.Forecasts.AsNoTracking()
            .Where(f => f.Kickoff >= fromTime && f.Kickoff <= now)
            .Select(f => new AccuracyForecast(f.FixtureId, f.Kickoff, f.League, f.HomeTeam, f.AwayTeam, f.GeneratedAt, f.ResultJson))
            .ToListAsync(cancellationToken);

        var ids = forecasts.Select(f => f.FixtureId).ToList();
        var results = await db.MatchResults.AsNoTracking()
            .Where(r => ids.Contains(r.FixtureId))
            .ToDictionaryAsync(r => r.FixtureId, cancellationToken);

        return Build(forecasts, results, from, to, recentCount);
    }

    public static AccuracyReportResponse Build(
        IReadOnlyList<AccuracyForecast> forecasts, IReadOnlyDictionary<int, MatchResult> results, DateOnly from, DateOnly to, int recentCount = RecentCount)
    {
        int pending = 0, voided = 0, excluded = 0;
        var evaluated = new List<Evaluated>();

        foreach (var f in forecasts)
        {
            if (!results.TryGetValue(f.FixtureId, out var r))
            {
                pending++;
                continue;
            }

            if (VoidStatuses.Contains(r.Status) || r.HomeGoals is null || r.AwayGoals is null)
            {
                voided++;
                continue;
            }

            var stored = Read(f.ResultJson);
            if (stored?.Outcomes is null)
            {
                excluded++;
                continue;
            }

            evaluated.Add(Evaluate(f, r, stored));
        }

        var picks = evaluated.SelectMany(e => e.Picks).ToList();
        var totals = new AccuracyTotalsResponse(
            forecasts.Count,
            evaluated.Count,
            pending,
            voided,
            excluded,
            evaluated.Count(e => e.ResultHit),
            Rate(evaluated.Count(e => e.ResultHit), evaluated.Count),
            evaluated.Count == 0 ? null : Math.Round(evaluated.Average(e => e.Brier), 3),
            picks.Count,
            picks.Count(p => p.Hit),
            Rate(picks.Count(p => p.Hit), picks.Count),
            picks.Count == 0 ? null : Math.Round(picks.Average(p => p.Confidence), 1),
            evaluated.Sum(e => e.Unsettled));

        var calibration = Buckets
            .Select(b => (b, list: picks.Where(p => p.Confidence >= b.From && p.Confidence <= b.To).ToList()))
            .Where(x => x.list.Count > 0)
            .Select(x => new AccuracyBucketResponse(x.b.From, x.b.To, x.list.Count, x.list.Count(p => p.Hit),
                Rate(x.list.Count(p => p.Hit), x.list.Count), Math.Round(x.list.Average(p => p.Confidence), 1)))
            .ToList();

        var markets = picks
            .GroupBy(p => p.Market)
            .Select(g => new AccuracyMarketResponse(g.Key, MarketLabels.GetValueOrDefault(g.Key, new LocalizedText(g.Key, g.Key)),
                g.Count(), g.Count(p => p.Hit), Rate(g.Count(p => p.Hit), g.Count()), Math.Round(g.Average(p => p.Confidence), 1),
                Math.Round(g.Average(p => p.Brier), 3)))
            .OrderByDescending(m => m.Picks)
            .ToList();

        // Model / piyasa / harman: yalnızca üçü de kayıtlı maçlar, aynı maçlarda karşılaştırılır.
        var sources = SourceLabels
            .Select(kv => (kv.Key, kv.Value, list: evaluated.Where(e => e.Sources.ContainsKey(kv.Key)).Select(e => e.Sources[kv.Key]).ToList()))
            .Where(x => x.list.Count > 0)
            .Select(x => new AccuracySourceResponse(x.Key, x.Value, x.list.Count, Math.Round(x.list.Average(v => v.Model), 3),
                Math.Round(x.list.Average(v => v.Market), 3), Math.Round(x.list.Average(v => v.Blended), 3)))
            .ToList();

        var versions = evaluated
            .GroupBy(e => e.Version)
            .Select(g =>
            {
                var versionPicks = g.SelectMany(e => e.Picks).ToList();

                return new AccuracyVersionResponse(g.Key, g.Count(), versionPicks.Count, versionPicks.Count(p => p.Hit),
                    Rate(versionPicks.Count(p => p.Hit), versionPicks.Count),
                    versionPicks.Count == 0 ? null : Math.Round(versionPicks.Average(p => p.Confidence), 1),
                    versionPicks.Count == 0 ? null : Math.Round(versionPicks.Average(p => p.Brier), 3));
            })
            .OrderByDescending(v => v.Matches)
            .ToList();

        var byAbsences = new[] { ("WithAbsences", true), ("WithoutAbsences", false) }
            .Select(x => (x.Item1, list: evaluated.Where(e => e.HadAbsences == x.Item2).ToList()))
            .Select(x =>
            {
                var groupPicks = x.list.SelectMany(e => e.Picks).ToList();

                return new AccuracyGroupResponse(x.Item1, x.list.Count, x.list.Count(e => e.ResultHit),
                    Rate(x.list.Count(e => e.ResultHit), x.list.Count),
                    groupPicks.Count, groupPicks.Count(p => p.Hit), Rate(groupPicks.Count(p => p.Hit), groupPicks.Count));
            })
            .ToList();

        // Sıra: başlama saati, aynı saatte fikstür numarası (azalan). İkinci anahtar sayfalamanın (AccuracySummaryController.Page) kararlı olması için gerekir: aynı saatte başlayan maçlar her istekte aynı sırada gelir.
        var recent = evaluated
            .OrderByDescending(e => e.Forecast.Kickoff)
            .ThenByDescending(e => e.Forecast.FixtureId)
            .Take(recentCount)
            .Select(e => new AccuracyMatchResponse(
                e.Forecast.FixtureId, e.Forecast.Kickoff, e.Forecast.League, TeamNames.Fix(e.Forecast.HomeTeam), TeamNames.Fix(e.Forecast.AwayTeam),
                $"{e.Result.HomeGoals}-{e.Result.AwayGoals}",
                e.Result.HalfTimeHomeGoals is { } hh && e.Result.HalfTimeAwayGoals is { } ha ? $"{hh}-{ha}" : null,
                e.Predicted, e.PredictedProbability, e.ResultHit, e.Picks.Count, e.Picks.Count(p => p.Hit), e.HadAbsences, e.TopPick))
            .ToList();

        // Ana sayfadaki isabet şeridi için gün gün seçilmiş tahmin isabeti (yalnızca tahmini değerlendirilen günler).
        var daily = evaluated
            .GroupBy(e => DateOnly.FromDateTime(e.Forecast.Kickoff))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var dayPicks = g.SelectMany(e => e.Picks).ToList();

                return new AccuracyDayResponse(g.Key, dayPicks.Count, dayPicks.Count(p => p.Hit), Rate(dayPicks.Count(p => p.Hit), dayPicks.Count));
            })
            .ToList();

        return new AccuracyReportResponse(from, to, totals, calibration, markets, byAbsences, recent, daily, sources, versions);
    }

    private static Evaluated Evaluate(AccuracyForecast f, MatchResult r, StoredForecast stored)
    {
        var o = stored.Outcomes!;
        int h = r.HomeGoals!.Value, a = r.AwayGoals!.Value;
        var actual = h > a ? "Home" : h == a ? "Draw" : "Away";

        // En yüksek olasılık; eşitlikte sıra Ev, Beraberlik, Deplasman.
        var (predicted, probability) = new[] { ("Home", o.Home), ("Draw", o.Draw), ("Away", o.Away) }
            .OrderByDescending(x => x.Item2).First();

        double Sq(int percent, string outcome) => Math.Pow(percent / 100.0 - (actual == outcome ? 1 : 0), 2);
        var brier = Sq(o.Home, "Home") + Sq(o.Draw, "Draw") + Sq(o.Away, "Away");

        var picks = new List<Pick>();
        var unsettled = 0;
        foreach (var p in stored.Predictions ?? [])
        {
            if (p.Confidence < MinPickConfidence)
                continue;

            var hit = p.Market is null || p.Selection is null ? null : PredictionSettler.Settle(p.Market, p.Selection, r);
            if (hit is null)
                unsettled++;
            else
                picks.Add(new Pick(p.Market!, p.Confidence, hit.Value, p.RawConfidence ?? p.Confidence));
        }

        // Öne çıkan tahmin: maç sayfasındaki gibi listenin ilki. Sonucu belirlenemiyorsa (ör. veri yok) gösterilmez.
        var topPick = stored.Predictions is [{ Label: { } label, Market: { } topMarket, Selection: { } topSelection } top, ..]
                      && PredictionSettler.Settle(topMarket, topSelection, r) is { } topHit
            ? new AccuracyTopPick(label, top.Confidence, topHit)
            : null;

        // Ön bilgiyle (maç gününden önce) üretilen tahmin de eksik listesini kullanmıştır.
        var hadAbsences = stored.Absences?.State is { } state
                          && (state.Equals(AbsenceReport.Ready, StringComparison.OrdinalIgnoreCase)
                              || state.Equals(AbsenceReport.Preliminary, StringComparison.OrdinalIgnoreCase));

        return new Evaluated(f, r, predicted, probability, predicted == actual, brier, picks, unsettled, hadAbsences,
            stored.Version ?? LegacyVersion, Sources(stored.Market, actual, h, a), topPick);
    }

    public const string LegacyVersion = "legacy";

    // Kayıttaki piyasa satırlarından (home, draw, away, over25, bttsYes) Brier skorları; satır eksikse o anahtar yok.
    private static Dictionary<string, (double Model, double Market, double Blended)> Sources(StoredMarket? market, string actual, int home, int away)
    {
        var result = new Dictionary<string, (double, double, double)>();
        var lines = (market?.Lines ?? []).Where(l => l.Key is not null).GroupBy(l => l.Key!).ToDictionary(g => g.Key, g => g.First());

        static double Sq(int percent, bool happened) => Math.Pow(percent / 100.0 - (happened ? 1 : 0), 2);

        if (lines.TryGetValue("home", out var h) && lines.TryGetValue("draw", out var d) && lines.TryGetValue("away", out var a))
        {
            double Sum(Func<StoredLine, int> pick) => Sq(pick(h), actual == "Home") + Sq(pick(d), actual == "Draw") + Sq(pick(a), actual == "Away");
            result["result"] = (Sum(l => l.Model), Sum(l => l.Market), Sum(l => l.Blended));
        }

        if (lines.TryGetValue("over25", out var o))
        {
            var over = home + away > 2;
            result["over25"] = (Sq(o.Model, over), Sq(o.Market, over), Sq(o.Blended, over));
        }

        if (lines.TryGetValue("bttsYes", out var b))
        {
            var btts = home > 0 && away > 0;
            result["bttsYes"] = (Sq(b.Model, btts), Sq(b.Market, btts), Sq(b.Blended, btts));
        }

        return result;
    }

    private static StoredForecast? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<StoredForecast>(json, JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static double? Rate(int hits, int total) => total == 0 ? null : Math.Round(hits * 100.0 / total, 1);
}