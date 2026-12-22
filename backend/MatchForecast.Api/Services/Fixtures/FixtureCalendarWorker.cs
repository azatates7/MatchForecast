using MatchForecast.Api.Options;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Common.Extensions;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Fixtures;

/*
 * Fikstür dosyasını haftada bir yeniler. Saatte bir bakar:
 * - Dosya yoksa hemen oluşturur (ilk kurulum).
 * - Dosya RefreshDays günden eskiyse ya da eksik günü varsa gece (03:00-06:00) yeniler; gece kaçtıysa bir gün sonra saat beklemeden.
 * - Denemeler arasında en az 20 saat bekler: kota ya da plan hatası her saat istek harcamasın.
 * Hangfire kullanılmaz: dosya bu sunucuya aittir, ortak kuyruktaki işi başka bir sunucu alabilir.
 */
public sealed class FixtureCalendarWorker(
    IServiceScopeFactory scopes,
    FixtureCalendarStore store,
    IOptions<FixtureCalendarOptions> options,
    IOptions<OddsProviderOptions> oddsOptions,
    ILogger<FixtureCalendarWorker> logger,
    TimeProvider clock) : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromHours(20);
    private const int NightStart = 3;
    private const int NightEnd = 6;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || string.IsNullOrWhiteSpace(oddsOptions.Value.ApiKey))
        {
            logger.LogInformation("Fixture calendar updates are off (FixtureCalendar:Enabled or OddsProvider:ApiKey).");

            return;
        }

        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            using var timer = new PeriodicTimer(CheckInterval);
            DateTimeOffset? lastAttempt = null;
            do
            {
                var now = clock.GetIstanbulNow();
                if (!IsDue(store.Read(), now, options.Value.RefreshDays, lastAttempt))
                    continue;

                lastAttempt = now;
                await RunAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Uygulama kapanıyor.
        }
    }

    /// <summary>
    /// Fikstür şimdi yenilenmeli mi.
    /// </summary>
    /// <param name="calendar">Kayıtlı fikstür; yoksa null.</param>
    /// <param name="now">Şu an, İstanbul saatiyle.</param>
    /// <param name="refreshDays">Yenileme aralığı (gün).</param>
    /// <param name="lastAttempt">Bu çalışmadaki son deneme.</param>
    /// <returns>Yenilenecekse true.</returns>
    public static bool IsDue(FixtureCalendar? calendar, DateTimeOffset now, int refreshDays, DateTimeOffset? lastAttempt)
    {
        if (lastAttempt is { } last && now - last < RetryInterval)
            return false;

        if (calendar is null)
            return true;

        var age = now - calendar.UpdatedAt;
        var limit = calendar.MissingDays.Count > 0 ? RetryInterval : TimeSpan.FromDays(Math.Max(1, refreshDays)) - TimeSpan.FromHours(4);

        return age >= limit && (now.Hour is >= NightStart and < NightEnd || age >= limit + TimeSpan.FromDays(1));
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<FixtureCalendarUpdater>().UpdateAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Fixture calendar update failed.");
        }
    }
}
