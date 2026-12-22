using MatchForecast.Api.Services.Accuracy;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Data.Configuration;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MatchForecast.Api.Controllers;

/*
 * Ana sayfadaki isabet şeridi: son 30 günün seçilmiş tahmin isabeti ve en çok tahmin yapılan marketler. Giriş yapmış herkes (misafir dahil) görür; ayrıntılı rapor (GET /api/accuracy) accuracy.view yetkisi ister.
 * - Hesap ayrıntılı raporla aynıdır (AccuracyReportBuilder); sonuç 1 saat önbellekte tutulur (her sayfa açılışında 30 günlük tahminler okunmasın). Redis yoksa her istekte hesaplanır.
 * - Seçilmiş tahmin sayısı MinPicks'ten azsa oran null döner; frontend şeridi göstermez (az örnekle yanıltıcı oran).
 * - Recent: son değerlendirilen maçların ilk sayfası (üyede RecentCount, misafirde GuestRecentCount maç; ana sayfadaki tablo), RecentNext sonraki sayfanın imleci; örnek az olsa da döner.
 * - Sonraki sayfalar GET /api/accuracy/summary/recent?before=<imleç> ile alınır. Sayfalama imleçlidir (keyset): imleç son satırın başlama saati ve fikstür numarasıdır, sonraki sayfa "bundan eski" maçlardır.
 *   Liste değişse de (yeni sonuç geldi, kayıt silindi) sayfalar kaymaz: aynı maç iki sayfada görünmez, silinen satır yüzünden başka satır atlanmaz. Sayfa numarası (offset) bu yüzden kullanılmaz.
 * - Listenin tamamı (son 30 gün) özetle aynı anda HomeAccuracyRecent anahtarında 1 saat tutulur; sayfa istekleri veritabanına gitmez. Yeni sonuç kaydedilince iki anahtar da silinir (ResultSettlementWorker).
 * - ResultAccuracy: maç sonucu (1X2) tahmininin isabeti; değerlendirilen maç MinResultMatches'ten azsa null. Seçilmiş tahmin oranından bağımsızdır (seçilmiş tahmin az olsa da gösterilebilir).
 * - Showcase: giriş ekranının sol bölümü (token istemez); 30 günlük isabet ve son değerlendirilen tek maçın tahmin sonucu.
 * - Buckets / MarketStats: güven aralığına ve tahmin türüne göre isabet (ana sayfadaki "Ortalamalar" ve "Tahmin türüne göre" tabloları; yönetimdeki raporla aynı sayılar). Seçilmiş tahmin az olduğunda dönmez.
 */
[ApiController]
[Route("api/accuracy/summary")]
public sealed class AccuracySummaryController(AppDbContext db, IRedisCacheService cache, TimeProvider clock) : ControllerBase
{
    public const int Days = 30;
    public const int MinPicks = 30;
    public const int MinResultMatches = 20;
    private const int MarketCount = 5;
    public const int RecentCount = 5;
    // Misafirin ana sayfasında üyeye göre daha az bölüm vardır; boş kalmasın diye liste daha uzundur.
    public const int GuestRecentCount = 10;
    public const int TrendDays = 14;
    // Günlük oran bu kadar tahminden azsa çizgide boşluk bırakılır (2-3 tahminlik gün %0 / %100 diye zıplamasın).
    public const int MinDayPicks = 5;
    // Kalibrasyon cümlesi için aralıkta en az bu kadar tahmin olmalı.
    public const int MinBucketPicks = 20;
    private const string CacheKey = CacheKeys.HomeAccuracy;
    private const string RecentCacheKey = CacheKeys.HomeAccuracyRecent;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(1);

    [HttpGet]
    public async Task<ActionResult<AccuracySummaryResponse>> Get(CancellationToken cancellationToken)
    {
        var summary = await SummaryAsync(cancellationToken);
        if (PageSize == RecentCount)
            return summary;

        var page = Page(await RecentAsync(cancellationToken), null, PageSize);

        return summary with { Recent = page.Items, RecentNext = page.NextCursor };
    }

    private int PageSize => GuestAccess.IsGuest(User) ? GuestRecentCount : RecentCount;

    /// <summary>
    /// Giriş ekranının sol bölümü: son 30 günün seçilmiş tahmin isabeti ve son değerlendirilen maçın tahmin sonucu.
    /// </summary>
    /// <remarks>
    /// - Token istemez; yalnızca tek maçın sonucu döner, liste ve ayrıntılı rapor yine giriş ister.
    /// - Sonuç LoginShowcase anahtarında 1 saat tutulur; yeni sonuç kaydedilince silinir (ResultSettlementWorker).
    /// - Tahmin sonucu okunamazsa LastMatch null döner; frontend yalnızca isabet kartını gösterir.
    /// </remarks>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>İsabet özeti ve son değerlendirilen maç.</returns>
    [AllowAnonymous]
    [HttpGet("showcase")]
    public async Task<ActionResult<LoginShowcaseResponse>> GetShowcase(CancellationToken cancellationToken)
    {
        if (await cache.GetAsync<LoginShowcaseResponse>(CacheKeys.LoginShowcase) is { } cached)
            return cached;

        var summary = await SummaryAsync(cancellationToken);
        LoginShowcaseMatch? last = null;
        if (ShowcaseCandidate(summary.Recent) is { } candidate
            && await ForecastSettlement.LoadSettledAsync(db, candidate.FixtureId, cancellationToken) is { Picks.Count: > 0 } settlement)
        {
            last = new LoginShowcaseMatch(candidate.FixtureId, candidate.Kickoff, candidate.League, candidate.HomeTeam, candidate.AwayTeam, settlement);
        }

        var showcase = new LoginShowcaseResponse(summary.Days, summary.Picks, summary.PickHitRate, last);
        await cache.SetAsync(CacheKeys.LoginShowcase, showcase, CacheTtl);

        return showcase;
    }

    /// <summary>
    /// Giriş ekranında gösterilecek maç: en yeni değerlendirilen ve en az bir seçilmiş tahmini olan maç.
    /// </summary>
    /// <param name="recent">Son değerlendirilen maçlar (en yeni önce).</param>
    /// <returns>Maç; uygun maç yoksa null.</returns>
    public static AccuracyMatchResponse? ShowcaseCandidate(IReadOnlyList<AccuracyMatchResponse> recent) =>
        recent.FirstOrDefault(m => m.Picks > 0);

    // Özet önbellekten; yoksa hesaplanır ve liste ile birlikte yazılır.
    private async Task<AccuracySummaryResponse> SummaryAsync(CancellationToken cancellationToken)
    {
        if (await cache.GetAsync<AccuracySummaryResponse>(CacheKey) is { } cached)
            return cached;

        var report = await AccuracyReportBuilder.LoadAsync(db, Days, clock.GetLocalNow().DateTime, cancellationToken, int.MaxValue);
        var summary = Summarize(report);
        await cache.SetAsync(CacheKey, summary, CacheTtl);
        await cache.SetAsync(RecentCacheKey, report.Recent, CacheTtl);

        return summary;
    }

    /// <summary>
    /// "Son değerlendirilen maçlar" listesinin imleçten sonraki sayfası.
    /// </summary>
    /// <remarks>
    /// İmleç verilmezse ilk sayfa döner (önceki sayfaya dönerken istemci sakladığı imleci gönderir; ilk sayfa için imleç yoktur).
    /// Geçersiz imleç 400 döner.
    /// </remarks>
    /// <param name="before">Önceki sayfanın son satırının imleci (AccuracyRecentPage.NextCursor); yoksa ilk sayfa.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Sayfa ve sonraki sayfanın imleci.</returns>
    [HttpGet("recent")]
    public async Task<ActionResult<AccuracyRecentPage>> GetRecent([FromQuery] string? before, CancellationToken cancellationToken)
    {
        (DateTime Kickoff, int FixtureId)? cursor = null;
        if (before is not null)
        {
            cursor = ParseCursor(before);
            if (cursor is null)
                return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]> { ["before"] = ["Geçersiz imleç."] }));
        }

        return Page(await RecentAsync(cancellationToken), cursor, PageSize);
    }

    // Listenin tamamı önbellekten; yoksa hesaplanıp yazılır.
    private async Task<IReadOnlyList<AccuracyMatchResponse>> RecentAsync(CancellationToken cancellationToken)
    {
        if (await cache.GetAsync<List<AccuracyMatchResponse>>(RecentCacheKey) is { } cached)
            return cached;

        var recent = (await AccuracyReportBuilder.LoadAsync(db, Days, clock.GetLocalNow().DateTime, cancellationToken, int.MaxValue)).Recent;
        await cache.SetAsync(RecentCacheKey, recent, CacheTtl);

        return recent;
    }

    /// <summary>
    /// En yeni önce sıralı listeden imleçten sonraki en çok size maçı keser.
    /// </summary>
    /// <remarks>
    /// "Sonra" başlama saati daha eski, aynı saatte fikstür numarası daha küçük demektir (AccuracyReportBuilder'ın sırası).
    /// İmlecin maçı listeden silinmiş olsa da karşılaştırma değerle yapıldığı için sayfa doğru yerden başlar.
    /// </remarks>
    /// <param name="recent">Başlama saati ve fikstür numarasına göre azalan sıralı maçlar.</param>
    /// <param name="before">Önceki sayfanın son satırı; null ise ilk sayfa.</param>
    /// <param name="size">Sayfadaki maç sayısı (üyede RecentCount, misafirde GuestRecentCount).</param>
    /// <returns>Sayfa; arkasında maç kalmadıysa NextCursor null.</returns>
    public static AccuracyRecentPage Page(IReadOnlyList<AccuracyMatchResponse> recent, (DateTime Kickoff, int FixtureId)? before,
        int size = RecentCount)
    {
        var items = recent
            .Where(m => before is not { } c || m.Kickoff < c.Kickoff || (m.Kickoff == c.Kickoff && m.FixtureId < c.FixtureId))
            .Take(size + 1)
            .ToList();
        var hasMore = items.Count > size;
        if (hasMore)
            items.RemoveAt(size);

        return new AccuracyRecentPage(items, hasMore ? Cursor(items[^1]) : null);
    }

    /// <summary>
    /// Satırın imleci: başlama saatinin tick değeri ve fikstür numarası ("639012345678900000_1234").
    /// </summary>
    /// <param name="m">Maç satırı.</param>
    /// <returns>İmleç.</returns>
    public static string Cursor(AccuracyMatchResponse m) => $"{m.Kickoff.Ticks}_{m.FixtureId}";

    /// <summary>
    /// İmleci çözer.
    /// </summary>
    /// <param name="cursor">Cursor ile üretilmiş imleç.</param>
    /// <returns>Başlama saati ve fikstür numarası; biçim hatalıysa null.</returns>
    public static (DateTime Kickoff, int FixtureId)? ParseCursor(string cursor)
    {
        var parts = cursor.Split('_');
        if (parts.Length != 2 || !long.TryParse(parts[0], out var ticks) || !int.TryParse(parts[1], out var id)
            || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            return null;
        }

        return (new DateTime(ticks), id);
    }

    public static AccuracySummaryResponse Summarize(AccuracyReportResponse report)
    {
        var totals = report.Totals;
        var page = Page(report.Recent, null);
        var recent = page.Items;
        var resultAccuracy = totals.Evaluated >= MinResultMatches ? totals.ResultAccuracy : null;
        if (totals.Picks < MinPicks)
        {
            return new AccuracySummaryResponse(Days, totals.Picks, null, [], recent,
                ResultMatches: totals.Evaluated, ResultAccuracy: resultAccuracy, RecentNext: page.NextCursor);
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
            totals.Evaluated, resultAccuracy, buckets, marketStats, page.NextCursor);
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