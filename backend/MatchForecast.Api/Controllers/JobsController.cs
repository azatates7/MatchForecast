using System.Globalization;
using Hangfire;
using Hangfire.Storage;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Settings;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Common;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Controllers;

/*
 * Zamanlanmış işler (jobs.manage yetkisi; Admin örtük olarak sahip). Admin panelindeki "Zamanlanmış işler" sekmesi kullanır.
 * - GET daily-forecasts: zamanlama (cron, saat, sonraki çalışma), süren çalışmanın ilerlemesi ve son çalışmanın özeti.
 * - POST daily-forecasts/run: işi hemen kuyruğa ekler; hedef maçların ✓'i kalkar ve tahminler yeniden üretilir.
 *   202 döner, iş arka planda sürer. Zaten çalışıyorsa 409.
 * - PUT daily-forecasts/schedule { "time": "HH:mm" }: her gün çalışma saatini değiştirir. Hangfire'da hemen geçerli olur (yeniden başlatma gerekmez) ve app_settings'teki DailyForecast:Cron'a yazılır, açılışta da bu değer kullanılır.
 * DailyForecast:Enabled=false ise Hangfire kayıtlı değildir; POST ve PUT 409 döner.
 */
[ApiController]
[Route("api/admin/jobs")]
[RequirePermission(PermissionKeys.JobsManage)]
public sealed class JobsController(
    IRedisCacheService cache,
    IOptions<DailyForecastOptions> options,
    IServiceProvider services,
    AppDbContext db,
    IWebHostEnvironment environment,
    ILogger<JobsController> logger) : ControllerBase
{
    private const string CronSettingKey = DailyForecastOptions.Section + ":Cron";

    [HttpGet("daily-forecasts")]
    public async Task<ActionResult<DailyForecastJobStatusResponse>> GetStatus()
    {
        var enabled = services.GetService<IBackgroundJobClient>() is not null;
        var job = enabled ? RecurringJob() : null;
        var cron = job?.Cron ?? options.Value.Cron;
        var nextRun = job?.NextExecution is { } utc ? new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : (DateTimeOffset?)null;
        return Ok(new DailyForecastJobStatusResponse(
            enabled,
            cron,
            DailyForecastJob.TimeOf(cron)?.ToString("HH:mm", CultureInfo.InvariantCulture),
            options.Value.TimeZone,
            nextRun,
            await cache.GetAsync<DailyForecastProgressResponse>(DailyForecastJob.RunningKey),
            await cache.GetAsync<DailyForecastRunResponse>(DailyForecastJob.LastRunKey)));
    }

    [HttpPost("daily-forecasts/run")]
    public async Task<IActionResult> Run()
    {
        var jobs = services.GetService<IBackgroundJobClient>();
        if (jobs is null)
            return Disabled();
        if (await cache.ExistsAsync(DailyForecastJob.RunningKey))
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                "İş zaten çalışıyor; bitince tekrar deneyin.", "The job is already running; try again when it finishes."));

        var jobId = jobs.Enqueue<DailyForecastJob>(j => j.RunAsync(true, CancellationToken.None));
        return Accepted(new { jobId });
    }

    [HttpPut("daily-forecasts/schedule")]
    public async Task<IActionResult> UpdateSchedule(UpdateJobScheduleRequest request, CancellationToken ct)
    {
        var recurring = services.GetService<IRecurringJobManager>();
        if (recurring is null)
            return Disabled();
        if (!TimeOnly.TryParseExact(request.Time?.Trim(), new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T(
                "Saat SS:dd biçiminde olmalı (ör. 00:15).", "Time must be in HH:mm format (e.g. 00:15)."));

        var cron = DailyForecastJob.DailyCron(time);

        // 1) Hangfire: hemen geçerli. 2) app_settings: yeniden başlatınca da aynı saat kalsın (açılışta bu değer okunur).
        recurring.AddOrUpdate<DailyForecastJob>(
            DailyForecastJob.RecurringJobId,
            job => job.RunAsync(false, CancellationToken.None),
            cron,
            new RecurringJobOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone) });
        await SaveCronSettingAsync(cron, ct);

        logger.LogInformation("Daily forecast schedule changed to {Cron} by {User}", cron, User.Identity?.Name);
        return NoContent();
    }

    private async Task SaveCronSettingAsync(string cron, CancellationToken ct)
    {
        var env = environment.EnvironmentName;
        var setting = await db.AppSettings.FirstOrDefaultAsync(x =>
            x.Environment == env && x.TargetProject == DatabaseSettings.TargetProject && x.Key == CronSettingKey, ct);
        if (setting is null)
        {
            db.AppSettings.Add(new AppSetting
            {
                Key = CronSettingKey,
                Value = cron,
                Description = "Gece maç analizinin zamanlaması (admin paneli → Zamanlanmış işler).",
                TargetProject = DatabaseSettings.TargetProject,
                Environment = env,
                CreatedBy = User.Identity?.Name ?? "System"
            });
        }
        else
        {
            setting.Value = cron;
            setting.IsEncrypted = false;
            setting.IsDeleted = false;
            setting.UpdatedAt = DateTime.Now;
            setting.UpdatedBy = User.Identity?.Name;
        }
        await db.SaveChangesAsync(ct);
    }

    private ObjectResult Disabled() => Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
        "Gece maç analizi kapalı (DailyForecast:Enabled=false).", "The nightly match analysis is disabled (DailyForecast:Enabled=false)."));

    // Hangfire'ın kayıtlı recurring job bilgisi (cron, sonraki çalışma); okunamazsa null.
    private RecurringJobDto? RecurringJob()
    {
        try
        {
            var storage = services.GetService<JobStorage>();
            if (storage is null)
                return null;
            using var connection = storage.GetConnection();
            return connection.GetRecurringJobs().FirstOrDefault(j => j.Id == DailyForecastJob.RecurringJobId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Daily forecast recurring job could not be read.");
            return null;
        }
    }
}