using Hangfire;
using MatchForecast.Api.Options;
using MatchForecast.Data.Entity;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Kaçan gece analizini açılışta telafi eder. Hangfire bellek içi çalıştığı için API planlı saatte kapalıysa (deploy, yeniden başlatma) o çalışma hiç yapılmaz ve yeniden açılınca da yakalanmaz.
 * Açılıştan StartupDelay sonra bir kez bakar: bugünün geçmiş son planlı saati (ör. 12:15 geçtiyse 12:15, yalnızca 00:15 geçtiyse 00:15) için o saatten sonra başlamış bir çalışma yoksa işi bir kez kuyruğa ekler (force=false: önbellekte hazır maçlar atlanır, yalnızca eksikler üretilir; başlatan = zamanlayıcı).
 * "Çalışma var" sayılanlar: job_runs'taki son gece analizi kaydı (iş bitince yazılır) ya da Hangfire'daki son tetiklenme (iş sürüyorsa; ör. API planlı saatten hemen önce açıldıysa). İkisi de yoksa çalışma kaçmıştır.
 * Gece yarısından sonra ilk planlı saate kadar telafi yapılmaz: dünün kaçan çalışması bugünün maçlarını kapsamaz.
 * Hata fail-open: telafi yapılamazsa yalnızca loglanır, uygulama etkilenmez. DailyForecast:Enabled=false ise kayıtlı değildir.
 */
public sealed class DailyForecastCatchUpService(
    IServiceScopeFactory scopes,
    IOptions<DailyForecastOptions> options,
    ILogger<DailyForecastCatchUpService> logger,
    TimeProvider clock) : BackgroundService
{
    // Hangfire sunucusu ve veritabanı hazır olsun; planlı saatte açılan API'de Hangfire'ın kendi tetiklemesi de görünsün.
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
    // Çalışma planlı saatten birkaç saniye sonra başlar; saat farkı / yuvarlama için pay.
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            var o = options.Value;
            var times = DailyForecastSchedule.Resolve(o);
            if (times.Count == 0)
                return; // Saat listesi yok (eski tip cron): telafi edilecek bir "günlük saat" bilinmiyor.

            using var scope = scopes.CreateScope();
            var sp = scope.ServiceProvider;
            var lastRun = (await sp.GetRequiredService<JobRunStore>().RecentAsync(JobRunNames.DailyForecasts, 1, stoppingToken))
                .FirstOrDefault()?.StartedAt;
            var lastTrigger = DailyForecastSchedule.ReadJobs(sp.GetRequiredService<JobStorage>())
                .Select(j => j.LastExecution).OfType<DateTime>()
                .Select(utc => (DateTimeOffset?)new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)))
                .Max();
            var latest = new[] { lastRun, lastTrigger }.Max();

            var timeZone = TimeZoneInfo.FindSystemTimeZoneById(o.TimeZone);
            if (MissedRun(times, timeZone, clock.GetLocalNow(), latest) is not { } missed)
                return;

            var jobId = sp.GetRequiredService<IBackgroundJobClient>()
                .Enqueue<DailyForecastJob>(j => j.RunAsync(false, null, CancellationToken.None));
            logger.LogWarning("Daily forecast run planned for {Missed} was missed (last run: {Last}); catch-up job {JobId} enqueued.",
                missed, latest?.ToString("u") ?? "none", jobId);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Daily forecast catch-up check failed.");
        }
    }

    /*
     * Kaçan planlı çalışmanın zamanı; kaçan yoksa null. Bugünün (tz'ye göre) şu ana kadar geçmiş en geç planlı saati alınır; latestStart o saatten (Tolerance payıyla) önceyse ya da hiç yoksa kaçmıştır.
     */
    public static DateTimeOffset? MissedRun(IReadOnlyList<TimeOnly> times, TimeZoneInfo timeZone, DateTimeOffset now, DateTimeOffset? latestStart)
    {
        var local = TimeZoneInfo.ConvertTime(now, timeZone);
        var passed = times.Where(t => t <= TimeOnly.FromDateTime(local.DateTime)).Cast<TimeOnly?>().Max();
        if (passed is not { } time)
            return null;

        var scheduledLocal = local.Date + time.ToTimeSpan();
        var scheduled = new DateTimeOffset(scheduledLocal, timeZone.GetUtcOffset(scheduledLocal));

        return latestStart is { } start && start >= scheduled - Tolerance ? null : scheduled;
    }
}