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
        var take = Math.Max(1, opt.MaxRequestsPerRun) * ApiFootballResultProvider.MaxIdsPerRequest;

        var pending = await db.Forecasts.AsNoTracking()
            .Where(f => f.Kickoff <= settleBefore && f.Kickoff >= lookbackFrom)
            .Where(f => !db.MatchResults.Any(r => r.FixtureId == f.FixtureId))
            .OrderBy(f => f.Kickoff)
            .Select(f => f.FixtureId)
            .Take(take)
            .ToListAsync(cancellationToken);

        var saved = 0;
        foreach (var batch in pending.Chunk(ApiFootballResultProvider.MaxIdsPerRequest))
        {
            var results = await provider.GetResultsAsync(batch, cancellationToken);
            foreach (var r in results.Where(r => batch.Contains(r.FixtureId)))
            {
                var final = Final.Contains(r.Status) && r.HomeGoals is not null && r.AwayGoals is not null;
                if (!final && !Void.Contains(r.Status))
                    continue;

                db.MatchResults.Add(new MatchResult
                {
                    FixtureId = r.FixtureId,
                    Status = r.Status,
                    HomeGoals = final ? r.HomeGoals : null,
                    AwayGoals = final ? r.AwayGoals : null,
                    HalfTimeHomeGoals = final ? r.HalfTimeHomeGoals : null,
                    HalfTimeAwayGoals = final ? r.HalfTimeAwayGoals : null,
                    HomeYellowCards = final ? r.HomeYellowCards : null,
                    AwayYellowCards = final ? r.AwayYellowCards : null,
                    CreatedAt = now
                });
                saved++;
            }

            // İşlem kayıtlarına (forecast_requests) maç sonucu yazılır: biten maçta "ev-dep", iptal/ertelemede durum kodu.
            // Toplu güncelleme yerine yükle-değiştir: testlerdeki InMemory sağlayıcı ExecuteUpdate desteklemez; maç başına satır sayısı (üretim sayısı) küçüktür.
            var settled = db.ChangeTracker.Entries<MatchResult>().Where(e => e.State == EntityState.Added).Select(e => e.Entity)
                .ToDictionary(x => x.FixtureId);
            if (settled.Count > 0)
            {
                var ids = settled.Keys.ToList();
                var requests = await db.ForecastRequests.Where(x => ids.Contains(x.FixtureId) && x.MatchResultScore == null).ToListAsync(cancellationToken);
                foreach (var request in requests)
                    request.MatchResultScore = ForecastStore.ResultScore(settled[request.FixtureId]);
            }

            // Her istekten sonra kaydedilir: sonraki istek kotaya takılırsa alınan sonuçlar kaybolmasın.
            await db.SaveChangesAsync(cancellationToken);
        }

        return (pending.Count, saved);
    }
}