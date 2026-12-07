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
 */
[ApiController]
[Route("api/accuracy/summary")]
public sealed class AccuracySummaryController(AppDbContext db, IRedisCacheService cache) : ControllerBase
{
    public const int Days = 30;
    public const int MinPicks = 30;
    private const int MarketCount = 4;
    public const int RecentCount = 10;
    private const string CacheKey = CacheKeys.HomeAccuracy;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(1);

    [HttpGet]
    public async Task<ActionResult<AccuracySummaryResponse>> Get(CancellationToken ct)
    {
        if (await cache.GetAsync<AccuracySummaryResponse>(CacheKey) is { } cached)
            return cached;

        var summary = Summarize(await AccuracyReportBuilder.LoadAsync(db, Days, ct));
        await cache.SetAsync(CacheKey, summary, CacheTtl);
        return summary;
    }

    public static AccuracySummaryResponse Summarize(AccuracyReportResponse report)
    {
        var totals = report.Totals;
        var recent = report.Recent.Take(RecentCount).ToList();
        if (totals.Picks < MinPicks)
            return new AccuracySummaryResponse(Days, totals.Picks, null, [], recent);

        var markets = report.Markets
            .Where(m => m.HitRate is not null)
            .OrderByDescending(m => m.Picks)
            .Take(MarketCount)
            .Select(m => new AccuracySummaryMarket(m.Market, m.Label, m.Picks, m.HitRate))
            .ToList();
        return new AccuracySummaryResponse(Days, totals.Picks, totals.PickHitRate, markets, recent);
    }
}