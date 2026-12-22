using System.Globalization;
using Hangfire;
using Hangfire.Storage;
using MatchForecast.Api.Options;
using MatchForecast.Common.Extensions;
using MatchForecast.Api.Services.Settings;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.Redis;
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
 * - GET daily-forecasts: çalışma saatleri, sonraki çalışma, saatleri en son değiştiren, süren çalışmanın ilerlemesi ve son 3 çalışmanın özeti (başlatan dahil; kalıcı kayıt job_runs tablosunda, JobRunStore). Maç öncesi yenilemenin durumu (açık mı, kaç dakika kala) ve son 5 çalışması da döner.
 * - POST daily-forecasts/run: işi hemen kuyruğa ekler (başlatan = istek yapan kullanıcı); hedef maçların ✓'i kalkar ve tahminler yeniden üretilir. 202 döner, iş arka planda sürer. Zaten çalışıyorsa 409.
 * - PUT daily-forecasts/schedule { "times": ["00:15", "12:15"] }: her gün çalışma saatleri (1-6 saat). Her saat ayrı bir Hangfire job'ı olur, cron'a DailyForecastSchedule çevirir. Hemen geçerli olur (yeniden başlatma gerekmez) ve app_settings'teki DailyForecast:Times'a yazılır; açılışta bu değer kullanılır.
 * DailyForecast:Enabled=false ise Hangfire kayıtlı değildir; POST ve PUT 409 döner.
 * - GET / POST / DELETE popular-teams: gece analizine her zaman alınan takımlar (popular_teams). Ekleme API-Football takım numarası + adla yapılır; numara admin maç listesinde takım adının yanında görünür. Aynı numara ikinci kez eklenirse 409.
 *   Değişiklik bir sonraki çalışmada geçerlidir (iş tabloyu her çalışmada okur).
 */
[ApiController]
[Route("api/admin/jobs")]
[RequirePermission(PermissionKeys.JobsManage)]
public sealed class JobsController(
    IRedisCacheService cache,
    IOptions<DailyForecastOptions> options,
    IServiceProvider services,
    AppDbContext db,
    JobRunStore runs,
    IOptions<ForecastOptions> forecastOptions,
    IWebHostEnvironment environment,
    ILogger<JobsController> logger,
    TimeProvider clock) : ControllerBase
{
    private const string TimesSettingKey = DailyForecastOptions.Section + ":Times";

    [HttpGet("daily-forecasts")]
    public async Task<ActionResult<DailyForecastJobStatusResponse>> GetStatus(CancellationToken cancellationToken)
    {
        var storage = services.GetService<JobStorage>();
        var enabled = storage is not null && services.GetService<IBackgroundJobClient>() is not null;
        IReadOnlyList<RecurringJobDto> jobs = enabled ? ReadJobs(storage!) : [];

        // Saatler Hangfire'daki job'lardan okunur (panelden değiştirildiyse yeni hali); job okunamazsa ayarlardan.
        var times = jobs.Select(j => DailyForecastSchedule.TimeOf(j.Cron)).OfType<TimeOnly>().Distinct().Order().ToList();
        if (jobs.Count == 0)
            times = DailyForecastSchedule.Resolve(options.Value).ToList();

        var legacyCron = jobs.FirstOrDefault(j => j.Id == DailyForecastSchedule.LegacyJobId && DailyForecastSchedule.TimeOf(j.Cron) is null)?.Cron;
        var nextRun = jobs.Select(j => j.NextExecution).OfType<DateTime>().Order().Cast<DateTime?>().FirstOrDefault();

        var setting = await TimesSettingQuery().AsNoTracking().FirstOrDefaultAsync(cancellationToken);

        return Ok(new DailyForecastJobStatusResponse(
            enabled,
            times.Select(t => t.ToString("HH:mm", CultureInfo.InvariantCulture)).ToList(),
            legacyCron,
            options.Value.TimeZone,
            nextRun is { } utc ? new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : null,
            setting is null ? null : setting.UpdatedBy ?? setting.CreatedBy,
            setting is null ? null : Istanbul(setting.UpdatedAt ?? setting.CreatedAt),
            await cache.GetAsync<DailyForecastProgressResponse>(DailyForecastJob.RunningKey),
            await RecentRunsAsync(cancellationToken),
            enabled && forecastOptions.Value.PreMatchRefresh,
            forecastOptions.Value.PreMatchMinutes,
            await runs.RecentAsync(JobRunNames.PreMatch, RecentPreMatchCount, cancellationToken)));
    }

    /*
     * Gece analizini elle başlatır. force=true (varsayılan, "Şimdi çalıştır"): hedeflerin önbelleği silinir, hepsi yeniden üretilir. force=false ("Eksikleri tamamla"): hedefler bugünkü kurallarla yeniden seçilip kaydedilir ("Günün popüler maçları" güncellenir; ör. PopularLeagues'e eklenen lig), yalnızca tahmini olmayan maçlar üretilir (gece işiyle aynı).
     */
    [HttpPost("daily-forecasts/run")]
    public async Task<IActionResult> Run([FromQuery] bool force = true)
    {
        var jobs = services.GetService<IBackgroundJobClient>();
        if (jobs is null)
            return Disabled();

        if (await cache.ExistsAsync(DailyForecastJob.RunningKey))
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                "İş zaten çalışıyor; bitince tekrar deneyin.", "The job is already running; try again when it finishes."));

        var by = User.Identity?.Name;
        var jobId = jobs.Enqueue<DailyForecastJob>(j => j.RunAsync(force, by, CancellationToken.None));
        logger.LogInformation("Daily forecast job {JobId} started manually by {User} (force: {Force})", jobId, by, force);

        return Accepted(new { jobId });
    }

    /*
     * İkinci yarı analizi işi (HalfTimeAnalysisJob) zamanlanmaz; buradan elle kuyruğa eklenir. O an devre arasında olan, analizi bulunan maçlar için ikinci yarı analizini üretir. Zaten çalışıyorsa 409.
     */
    [HttpPost("half-time/run")]
    public async Task<IActionResult> RunHalfTime()
    {
        var jobs = services.GetService<IBackgroundJobClient>();
        if (jobs is null)
            return Disabled();

        if (!forecastOptions.Value.SecondHalf)
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                "İkinci yarı analizi kapalı (Forecast:SecondHalf=false).", "The second-half analysis is disabled (Forecast:SecondHalf=false)."));

        if (await cache.ExistsAsync(HalfTimeAnalysisJob.RunningKey))
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                "İş zaten çalışıyor; bitince tekrar deneyin.", "The job is already running; try again when it finishes."));

        var jobId = jobs.Enqueue<HalfTimeAnalysisJob>(j => j.RunAsync(CancellationToken.None));
        logger.LogInformation("Half-time analysis job {JobId} started manually by {User}", jobId, User.Identity?.Name);

        return Accepted(new { jobId });
    }

    [HttpPut("daily-forecasts/schedule")]
    public async Task<IActionResult> UpdateSchedule(UpdateJobScheduleRequest request, CancellationToken cancellationToken)
    {
        var recurring = services.GetService<IRecurringJobManager>();
        var storage = services.GetService<JobStorage>();
        if (recurring is null || storage is null)
            return Disabled();

        var raw = request.Times ?? [];
        var times = raw.Select(s => DailyForecastSchedule.TryParseTime(s, out var t) ? t : (TimeOnly?)null).ToList();
        if (times.Count == 0 || times.Count > DailyForecastSchedule.MaxTimes || times.Any(t => t is null))
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T(
                $"1 ile {DailyForecastSchedule.MaxTimes} arasında saat girin (SS:dd, ör. 00:15).",
                $"Enter between 1 and {DailyForecastSchedule.MaxTimes} times (HH:mm, e.g. 00:15)."));

        var distinct = times.OfType<TimeOnly>().Distinct().Order().ToList();

        // 1) Hangfire: hemen geçerli. 2) app_settings: yeniden başlatınca da aynı saatler kalsın.
        DailyForecastSchedule.Replace(recurring, storage, distinct, options.Value.TimeZone);
        await SaveTimesSettingAsync(DailyForecastSchedule.Format(distinct), cancellationToken);

        logger.LogInformation("Daily forecast schedule changed to {Times} by {User}", DailyForecastSchedule.Format(distinct), User.Identity?.Name);

        return NoContent();
    }

    [HttpGet("popular-teams")]
    public async Task<IReadOnlyList<PopularTeamResponse>> GetPopularTeams(CancellationToken cancellationToken) =>
        (await db.PopularTeams.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken))
            .Select(ToResponse).ToList();

    [HttpPost("popular-teams")]
    public async Task<ActionResult<PopularTeamResponse>> AddPopularTeam(PopularTeamRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name.Trim();
        if (name.Length == 0)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T("Takım adı boş olamaz.", "Team name cannot be empty."));

        if (await db.PopularTeams.AnyAsync(x => x.TeamId == request.TeamId, cancellationToken))
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                $"{request.TeamId} numaralı takım zaten listede.", $"Team {request.TeamId} is already in the list."));

        var team = new PopularTeam { TeamId = request.TeamId, Name = name, CreatedAt = clock.GetLocalNow().DateTime, CreatedBy = User.Identity?.Name };
        db.PopularTeams.Add(team);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Popular team {TeamId} ({Name}) added by {User}", team.TeamId, team.Name, team.CreatedBy);

        return ToResponse(team);
    }

    [HttpDelete("popular-teams/{teamId:int}")]
    public async Task<IActionResult> RemovePopularTeam(int teamId, CancellationToken cancellationToken)
    {
        var removed = await db.PopularTeams.Where(x => x.TeamId == teamId).ExecuteDeleteAsync(cancellationToken);
        if (removed == 0)
            return NotFound();

        logger.LogInformation("Popular team {TeamId} removed by {User}", teamId, User.Identity?.Name);

        return NoContent();
    }

    private static PopularTeamResponse ToResponse(PopularTeam x) => new(x.TeamId, x.Name, Istanbul(x.CreatedAt), x.CreatedBy);

    private const int RecentRunCount = 3;
    private const int RecentPreMatchCount = 5;

    // Kalıcı kayıt (job_runs). Tablo henüz boşsa (yeni sürüme geçiş) Redis'teki eski geçmiş gösterilir.
    private async Task<IReadOnlyList<DailyForecastRunResponse>> RecentRunsAsync(CancellationToken cancellationToken)
    {
        var stored = await runs.RecentAsync(JobRunNames.DailyForecasts, RecentRunCount, cancellationToken);
        if (stored.Count > 0)
            return stored;

        var history = await cache.GetAsync<List<DailyForecastRunResponse>>(DailyForecastJob.HistoryKey);
        if (history is { Count: > 0 })
            return history.Take(RecentRunCount).ToList();

        var legacy = await cache.GetAsync<DailyForecastRunResponse>(DailyForecastJob.LegacyLastRunKey);

        return legacy is null ? [] : [legacy];
    }

    private IQueryable<AppSetting> TimesSettingQuery()
    {
        var env = environment.EnvironmentName;

        return db.AppSettings.Where(x =>
            x.Environment == env && x.TargetProject == DatabaseSettings.TargetProject && x.Key == TimesSettingKey && !x.IsDeleted);
    }

    private async Task SaveTimesSettingAsync(string value, CancellationToken cancellationToken)
    {
        var env = environment.EnvironmentName;
        // IsDeleted filtresi olmadan aranır: silinmiş bir satır varsa tekrar kullanılır (benzersiz indeks: ortam + proje + anahtar).
        var setting = await db.AppSettings.FirstOrDefaultAsync(x =>
            x.Environment == env && x.TargetProject == DatabaseSettings.TargetProject && x.Key == TimesSettingKey, cancellationToken);
        if (setting is null)
        {
            db.AppSettings.Add(new AppSetting
            {
                Key = TimesSettingKey,
                Value = value,
                Description = "Gece maç analizinin her gün çalışma saatleri (admin paneli => Zamanlanmış işler).",
                TargetProject = DatabaseSettings.TargetProject,
                Environment = env,
                CreatedBy = User.Identity?.Name ?? "System"
            });
        }
        else
        {
            setting.Value = value;
            setting.IsEncrypted = false;
            setting.IsDeleted = false;
            setting.UpdatedAt = clock.GetLocalNow().DateTime;
            setting.UpdatedBy = User.Identity?.Name;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    // app_settings zamanları İstanbul yerel saatiyle (Kind = Unspecified) tutulur.
    private static DateTimeOffset Istanbul(DateTime local) =>
        new(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), IstanbulTime.Zone.GetUtcOffset(local));

    private ObjectResult Disabled() => Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
        "Gece maç analizi kapalı (DailyForecast:Enabled=false).", "The nightly match analysis is disabled (DailyForecast:Enabled=false)."));

    // Hangfire'daki gece analizi job'ları; okunamazsa boş.
    private IReadOnlyList<RecurringJobDto> ReadJobs(JobStorage storage)
    {
        try
        {
            return DailyForecastSchedule.ReadJobs(storage);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Daily forecast recurring jobs could not be read.");

            return [];
        }
    }
}