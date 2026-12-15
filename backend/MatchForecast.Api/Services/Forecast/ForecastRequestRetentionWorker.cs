using MatchForecast.Data.Configuration;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Forecast;

/*
 * forecast_requests (tahmin işlem kaydı: üretim + görüntüleme) en fazla RetentionDays gün (varsayılan 30) tutulur; günde bir işlem tarihi (requested_at) daha eski satırlar silinir. Görüntülemeler de kaydedildiği için tablo hızlı büyür; sınır olmazsa Supabase'de yer ve sorgu süresi artar. Toplu silme requested_at indeksini kullanır. Hangfire'a bağlı değildir (gece işi kapalıyken de çalışır); TokenCleanUpWorker ile aynı yapı: açılıştan kısa süre sonra ilk tur, hata loglanır.
 */
public sealed class ForecastRequestRetentionWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ForecastRequestRetentionWorker> logger,
    TimeProvider clock) : BackgroundService
{
    public const int DefaultRetentionDays = 30;
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            using var timer = new PeriodicTimer(Interval);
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
            var days = Math.Max(1, configuration.GetValue("ForecastRequests:RetentionDays", DefaultRetentionDays));
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var deleted = await CleanupAsync(db, clock.GetLocalNow().DateTime.AddDays(-days), cancellationToken);
            logger.LogInformation("Tahmin işlem kaydı temizliği: {Count} satır silindi ({Days} günden eski).", deleted, days);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Tahmin işlem kaydı temizliği başarısız oldu.");
        }
    }

    // Uygulamanın geri kalanı gibi İstanbul saati; DB'ye aynı dönüştürücüyle (UTC) gider.
    public static async Task<int> CleanupAsync(AppDbContext db, DateTime olderThan, CancellationToken cancellationToken)
    {
        var old = db.ForecastRequests.Where(x => x.RequestedAt < olderThan);
        if (db.Database.IsRelational())
            return await old.ExecuteDeleteAsync(cancellationToken);

        // Testlerdeki bellek içi sağlayıcı ExecuteDelete desteklemez; kayıtlar yüklenip silinir.
        var rows = await old.ToListAsync(cancellationToken);
        db.ForecastRequests.RemoveRange(rows);
        await db.SaveChangesAsync(cancellationToken);

        return rows.Count;
    }
}