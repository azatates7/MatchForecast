using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Data.Configuration;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;

namespace MatchForecast.Api.Controllers;

/*
 * Ana sayfadaki isabet şeridi: son 30 günün seçilmiş tahmin isabeti ve en çok tahmin yapılan marketler. Giriş yapmış herkes
 * (misafir dahil) görür; ayrıntılı rapor (GET /api/accuracy) accuracy.view yetkisi ister.
 * - Hesap ayrıntılı raporla aynıdır (AccuracyReportBuilder); sonuç 1 saat önbellekte tutulur (her sayfa açılışında 30
 *   günlük tahminler okunmasın). Redis yoksa her istekte hesaplanır.
 * - Seçilmiş tahmin sayısı MinPicks'ten azsa oran null döner; frontend şeridi göstermez (az örnekle yanıltıcı oran).
 * - Recent: son değerlendirilen RecentCount maç (ana sayfadaki tablo); örnek az olsa da döner.
 * - ResultAccuracy: maç sonucu (1X2) tahmininin isabeti; değerlendirilen maç MinResultMatches'ten azsa null. Seçilmiş
 *   tahmin oranından bağımsızdır (seçilmiş tahmin az olsa da gösterilebilir).
 * - Buckets / MarketStats: güven aralığına ve tahmin türüne göre isabet (ana sayfadaki "Ortalamalar" ve "Tahmin türüne
 *   göre" tabloları; yönetimdeki raporla aynı sayılar). Seçilmiş tahmin az olduğunda dönmez.
 */
[ApiController]
[Route("api/accuracy/summary")]
public sealed class AccuracySummaryController(AppDbContext db, IRedisCacheService cache, TimeProvider clock) : ControllerBase
{
    public const int Days = 30;
    public const int MinPicks = 30;
    public const int MinResultMatches = 20;
    private const int MarketCount = 5;
    public const int RecentCount = 10;
    public const int TrendDays = 14;
    // Günlük oran bu kadar tahminden azsa çizgide boşluk bırakılır (2-3 tahminlik gün %0 / %100 diye zıplamasın).
    public const int MinDayPicks = 5;
    // Kalibrasyon cümlesi için aralıkta en az bu kadar tahmin olmalı.
    public const int MinBucketPicks = 20;
    private const string CacheKey = CacheKeys.HomeAccuracy;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(1);

    [HttpGet]
    public async Task<ActionResult<AccuracySummaryResponse>> Get(CancellationToken ct)
    {
        if (await cache.GetAsync<AccuracySummaryResponse>(CacheKey) is { } cached)
            return cached;

        var summary = Summarize(await AccuracyReportBuilder.LoadAsync(db, Days, clock.GetLocalNow().DateTime, ct));
        await cache.SetAsync(CacheKey, summary, CacheTtl);

        return summary;
    }

    public static AccuracySummaryResponse Summarize(AccuracyReportResponse report)
    {
        var totals = report.Totals;
        var recent = report.Recent.Take(RecentCount).ToList();
        var resultAccuracy = totals.Evaluated >= MinResultMatches ? totals.ResultAccuracy : null;
        if (totals.Picks < MinPicks)
        {
            return new AccuracySummaryResponse(Days, totals.Picks, null, [], recent,
                ResultMatches: totals.Evaluated, ResultAccuracy: resultAccuracy);
        }

        var markets = report.Markets
            .Where(m => m.HitRate is not null)
            .OrderByDescending(m => m.Picks)
            .Take(MarketCount)
            .Select(m => new AccuracySummaryMarket(m.Market, m.Label, m.Picks, m.HitRate))
            .ToList();

        var buckets = report.Calibration.Where(b => b.Picks > 0).ToList();
        var marketStats = report.Markets.Where(m => m.Picks > 0).OrderByDescending(m => m.Picks).ToList();

        return new AccuracySummaryResponse(Days, totals.Picks, totals.PickHitRate, markets, recent, Trend(report), Calibration(report),
            totals.Evaluated, resultAccuracy, buckets, marketStats);
    }

    // Son TrendDays gün, eksik günler 0 tahminle doldurulur ki çizgi gün gün ilerlesin.
    public static IReadOnlyList<AccuracyDayResponse> Trend(AccuracyReportResponse report)
    {
        var byDate = (report.Daily ?? []).ToDictionary(d => d.Date);

        return Enumerable.Range(0, TrendDays)
            .Select(i => report.To.AddDays(i - TrendDays + 1))
            .Select(date => byDate.TryGetValue(date, out var d)
                ? d with { HitRate = d.Picks >= MinDayPicks ? d.HitRate : null }
                : new AccuracyDayResponse(date, 0, 0, null))
            .ToList();
    }

    public static AccuracyBucketResponse? Calibration(AccuracyReportResponse report) =>
        report.Calibration
            .Where(b => b.From >= 60 && b.Picks >= MinBucketPicks && b.HitRate is not null)
            .OrderByDescending(b => b.Picks)
            .FirstOrDefault();
}