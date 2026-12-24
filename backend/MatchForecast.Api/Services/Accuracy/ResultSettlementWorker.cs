using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Options;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;

namespace MatchForecast.Api.Services.Accuracy;

/*
 * Tahmini yapılmış ve bitmiş olması gereken maçların sonucunu toplar (match_results), isabet raporu bunu kullanır.
 * - Aday: başlama saatinin üzerinden 115 dk geçmiş (90 + devre arası + uzatmalar), Accuracy:LookbackDays'ten eski olmayan ve sonucu olmayan tahminler (en eski önce). Daha eskiler için vazgeçilir (ör. canlı takibi olmayan, hep "NS" görünen ligler).
 * - Bir turda en fazla Accuracy:MaxRequestsPerRun istek, her istekte 20 maç.
 * - Bitmiş maç (FT/AET/PEN) skoruyla, oynanmayacak maç (PST/CANC/ABD/AWD/WO) skorsuz kaydedilir; diğerleri (hâlâ canlı, "NS") kaydedilmez, sonraki turda tekrar sorulur.
 * - Ertelenen maç ("PST") kesin sonuç değildir: maç 1-2 ay sonra da oynanabilir. Bu satır asıl başlama saatinden Accuracy:PostponedLookbackDays (120) gün boyunca, en fazla Accuracy:PostponedRecheckHours (12) saatte bir tekrar sorulur; maç oynanınca (ya da iptal edilince) aynı satır güncellenir. Satırın CreatedAt'i son kontrol anıdır.
 * - Fail-open: API-Football hatası (kota vb.) loglanır, tur atlanır; uygulamanın geri kalanı etkilenmez.
 * - Yeni sonuç kaydedilince ana sayfa isabet önbelleği (CacheKeys.HomeAccuracy) ve giriş ekranı özeti (CacheKeys.LoginShowcase) silinir; "Son sonuçlar" 1 saat beklemez.
 * - API-Football anahtarı yoksa (testler, yerel geliştirme) hiçbir şey yapılmaz.
 */
public sealed class ResultSettlementWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<AccuracyOptions> options,
    IOptions<OddsProviderOptions> oddsOptions,
    ILogger<ResultSettlementWorker> logger,
    TimeProvider clock) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
    // Bitmemiş maç (uzatmalı/penaltılı kupa maçı vb.) kaydedilmez, sonraki turda tekrar sorulur.
    public static readonly TimeSpan SettleAfterKickoff = TimeSpan.FromMinutes(115);

    private static readonly HashSet<string> Final = new(StringComparer.OrdinalIgnoreCase) { "FT", "AET", "PEN" };
    private static readonly HashSet<string> Void = new(StringComparer.OrdinalIgnoreCase) { "PST", "CANC", "ABD", "AWD", "WO" };

    /// <summary>
    /// Ertelendi: maç yeni bir tarihte oynanabilir, sonuç kesin değildir.
    /// </summary>
    public const string Postponed = "PST";

    /// <summary>
    /// Kayıtlı sonuç kesin mi: ertelenen maçın satırı ("PST") kesin değildir, maç sonradan oynanabilir.
    /// </summary>
    /// <param name="result">Kayıtlı maç sonucu.</param>
    /// <returns>Kesinse true; ertelenmişse false.</returns>
    public static bool IsSettled(MatchResult result) => !string.Equals(result.Status, Postponed, StringComparison.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opt = options.Value;
        if (!opt.Enabled || string.IsNullOrWhiteSpace(oddsOptions.Value.ApiKey))
        {
            logger.LogInformation("Maç sonucu toplama kapalı (Accuracy:Enabled veya OddsProvider:ApiKey).");

            return;
        }

        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(5, opt.IntervalMinutes)));
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Uygulama kapanıyor.
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var (requested, saved) = await SettleAsync(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                scope.ServiceProvider.GetRequiredService<IMatchResultProvider>(),
                options.Value, clock.GetLocalNow().DateTime, cancellationToken);
            if (requested > 0)
                logger.LogInformation("Maç sonucu toplama: {Requested} maç soruldu, {Saved} sonuç kaydedildi.", requested, saved);

            if (saved > 0)
            {
                var cache = scope.ServiceProvider.GetRequiredService<IRedisCacheService>();
                await cache.RemoveAsync(CacheKeys.HomeAccuracy);
                await cache.RemoveAsync(CacheKeys.LoginShowcase);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Maç sonucu toplama başarısız oldu; sonraki turda tekrar denenecek.");
        }
    }

    // Test edilebilsin diye zaman ve bağımlılıklar parametre. Dönüş: sorulan maç sayısı, kaydedilen sonuç sayısı.
    public static async Task<(int Requested, int Saved)> SettleAsync(
        AppDbContext db, IMatchResultProvider provider, AccuracyOptions opt, DateTime now, CancellationToken cancellationToken)
    {
        var settleBefore = now - SettleAfterKickoff;
        var lookbackFrom = now.AddDays(-Math.Max(1, opt.LookbackDays));
        var postponedFrom = now.AddDays(-Math.Max(opt.LookbackDays, opt.PostponedLookbackDays));
        var recheckBefore = now.AddHours(-Math.Max(1, opt.PostponedRecheckHours));
        var cardsFrom = now.AddDays(-Math.Max(0, opt.CardsLookbackDays));
        var cardsBefore = now.AddHours(-Math.Max(1, opt.CardsRecheckHours));
        var take = Math.Max(1, opt.MaxRequestsPerRun) * ApiFootballResultProvider.MaxIdsPerRequest;

        // Sonucu olmayan maç LookbackDays içinde; ertelenmiş maç PostponedLookbackDays içinde, son kontrolünün üzerinden PostponedRecheckHours geçtiyse sorulur.
        // Skoru gelmiş ama kartları gelmemiş maç CardsLookbackDays içinde, CardsRecheckHours saatte bir sorulur.
        var pending = await db.Forecasts.AsNoTracking()
            .Where(f => f.Kickoff <= settleBefore)
            .Where(f => (f.Kickoff >= lookbackFrom && !db.MatchResults.Any(r => r.FixtureId == f.FixtureId))
                || (f.Kickoff >= postponedFrom && db.MatchResults.Any(r => r.FixtureId == f.FixtureId && r.Status == Postponed && r.CreatedAt <= recheckBefore))
                || (f.Kickoff >= cardsFrom && db.MatchResults.Any(r => r.FixtureId == f.FixtureId && r.HomeGoals != null && r.HomeYellowCards == null && r.CreatedAt <= cardsBefore)))
            .OrderBy(f => f.Kickoff)
            .Select(f => f.FixtureId)
            .Take(take)
            .ToListAsync(cancellationToken);

        var saved = 0;
        foreach (var batch in pending.Chunk(ApiFootballResultProvider.MaxIdsPerRequest))
        {
            // Kesin olmayan kayıtlar: ertelenmiş ya da kartları gelmemiş maçlar.
            var open = await db.MatchResults.Where(r => batch.Contains(r.FixtureId) && (r.Status == Postponed || r.HomeYellowCards == null))
                .ToDictionaryAsync(r => r.FixtureId, cancellationToken);
            var changed = new Dictionary<int, MatchResult>();
            var results = await provider.GetResultsAsync(batch, cancellationToken);
            foreach (var r in results.Where(r => batch.Contains(r.FixtureId)))
            {
                var final = Final.Contains(r.Status) && r.HomeGoals is not null && r.AwayGoals is not null;
                if (!final && !Void.Contains(r.Status))
                    continue;

                // Ertelenen maç hâlâ ertelenmiş ya da kartlar hâlâ gelmemiş: satır zaten var, değişiklik yok.
                if (open.TryGetValue(r.FixtureId, out var row)
                    && (string.Equals(r.Status, Postponed, StringComparison.OrdinalIgnoreCase) || (IsSettled(row) && r.HomeYellowCards is null)))
                    continue;

                if (row is null)
                {
                    row = new MatchResult { FixtureId = r.FixtureId };
                    db.MatchResults.Add(row);
                }

                row.Status = r.Status;
                row.HomeGoals = final ? r.HomeGoals : null;
                row.AwayGoals = final ? r.AwayGoals : null;
                row.HalfTimeHomeGoals = final ? r.HalfTimeHomeGoals : null;
                row.HalfTimeAwayGoals = final ? r.HalfTimeAwayGoals : null;
                row.HomeYellowCards = final ? r.HomeYellowCards : null;
                row.AwayYellowCards = final ? r.AwayYellowCards : null;
                row.CreatedAt = now;
                changed[r.FixtureId] = row;
                saved++;
            }

            // Hâlâ bekleyen maçın (ertelenmiş, yeni tarihi gelmemiş, kartları gelmemiş) son kontrol anı yazılır: süresi dolmadan tekrar sorulmaz.
            foreach (var waiting in open.Values.Where(x => !changed.ContainsKey(x.FixtureId)))
                waiting.CreatedAt = now;

            // İşlem kayıtlarına (forecast_requests) maç sonucu yazılır: biten maçta "ev-dep", iptal/ertelemede durum kodu. Ertelenip sonradan oynanan maçta "PST" yerine skor yazılır.
            // Toplu güncelleme yerine yükle-değiştir: testlerdeki InMemory sağlayıcı ExecuteUpdate desteklemez; maç başına satır sayısı (üretim sayısı) küçüktür.
            if (changed.Count > 0)
            {
                var ids = changed.Keys.ToList();
                var requests = await db.ForecastRequests
                    .Where(x => ids.Contains(x.FixtureId) && (x.MatchResultScore == null || x.MatchResultScore == Postponed))
                    .ToListAsync(cancellationToken);
                foreach (var request in requests)
                    request.MatchResultScore = ForecastStore.ResultScore(changed[request.FixtureId]);
            }

            // Her istekten sonra kaydedilir: sonraki istek kotaya takılırsa alınan sonuçlar kaybolmasın.
            await db.SaveChangesAsync(cancellationToken);
        }

        return (pending.Count, saved);
    }
}