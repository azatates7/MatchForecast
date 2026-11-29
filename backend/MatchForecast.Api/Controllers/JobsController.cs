using Hangfire;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;

namespace MatchForecast.Api.Controllers;

/*
 * Zamanlanmış işler (jobs.manage yetkisi; Admin örtük olarak sahip).
 * - GET daily-forecasts: gece maç analizinin son çalışma özeti; hiç çalışmadıysa 204.
 * - POST daily-forecasts/run: işi beklemeden kuyruğa ekler (test veya gece çalışması kaçtıysa). 202 döner; iş arka planda sürer.
 * DailyForecast:Enabled=false ise Hangfire kayıtlı değildir ve POST 409 döner.
 */
[ApiController]
[Route("api/admin/jobs")]
[RequirePermission(PermissionKeys.JobsManage)]
public sealed class JobsController(IRedisCacheService cache, IServiceProvider services) : ControllerBase
{
    [HttpGet("daily-forecasts")]
    public async Task<ActionResult<DailyForecastRunResponse>> GetLastRun()
    {
        var run = await cache.GetAsync<DailyForecastRunResponse>(DailyForecastJob.LastRunKey);
        return run is null ? NoContent() : Ok(run);
    }

    [HttpPost("daily-forecasts/run")]
    public IActionResult Run()
    {
        var jobs = services.GetService<IBackgroundJobClient>();
        if (jobs is null)
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                "Gece maç analizi kapalı (DailyForecast:Enabled=false).", "The nightly match analysis is disabled (DailyForecast:Enabled=false)."));

        var jobId = jobs.Enqueue<DailyForecastJob>(j => j.RunAsync(CancellationToken.None));
        
        return Accepted(new { jobId });
    }
}