using Hangfire;
using Hangfire.Storage;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Controllers;

/*
 * Zamanlanmış işler (jobs.manage yetkisi; Admin örtük olarak sahip). Admin panelindeki "Zamanlanmış işler" sekmesi kullanır.
 * - GET daily-forecasts: zamanlama (cron, sonraki çalışma), süren çalışmanın ilerlemesi ve son çalışmanın özeti.
 * - POST daily-forecasts/run: işi hemen kuyruğa ekler; tahminler yeniden üretilir (önbellektekilerin üzerine yazılır).
 *   202 döner, iş arka planda sürer. Zaten çalışıyorsa 409. DailyForecast:Enabled=false ise Hangfire kayıtlı değildir, 409.
 */
[ApiController]
[Route("api/admin/jobs")]
[RequirePermission(PermissionKeys.JobsManage)]
public sealed class JobsController(
    IRedisCacheService cache,
    IOptions<DailyForecastOptions> options,
    IServiceProvider services,
    ILogger<JobsController> logger) : ControllerBase
{
    [HttpGet("daily-forecasts")]
    public async Task<ActionResult<DailyForecastJobStatusResponse>> GetStatus()
    {
        var opt = options.Value;
        var enabled = services.GetService<IBackgroundJobClient>() is not null;
        return Ok(new DailyForecastJobStatusResponse(
            enabled,
            opt.Cron,
            opt.TimeZone,
            enabled ? NextRun() : null,
            await cache.GetAsync<DailyForecastProgressResponse>(DailyForecastJob.RunningKey),
            await cache.GetAsync<DailyForecastRunResponse>(DailyForecastJob.LastRunKey)));
    }

    [HttpPost("daily-forecasts/run")]
    public async Task<IActionResult> Run()
    {
        var jobs = services.GetService<IBackgroundJobClient>();
        if (jobs is null)
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                "Gece maç analizi kapalı (DailyForecast:Enabled=false).", "The nightly match analysis is disabled (DailyForecast:Enabled=false)."));
        if (await cache.ExistsAsync(DailyForecastJob.RunningKey))
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                "İş zaten çalışıyor; bitince tekrar deneyin.", "The job is already running; try again when it finishes."));

        var jobId = jobs.Enqueue<DailyForecastJob>(j => j.RunAsync(true, CancellationToken.None));
        return Accepted(new { jobId });
    }

    // Hangfire'ın kayıtlı recurring job bilgisinden; okunamazsa null (ekranda "bilinmiyor").
    private DateTimeOffset? NextRun()
    {
        try
        {
            var storage = services.GetService<JobStorage>();
            if (storage is null)
                return null;
            using var connection = storage.GetConnection();
            var next = connection.GetRecurringJobs().FirstOrDefault(j => j.Id == DailyForecastJob.RecurringJobId)?.NextExecution;
            return next is { } utc ? new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Next run of the daily forecast job could not be read.");
            return null;
        }
    }
}