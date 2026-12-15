using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Services.Forecast;

/*
 * İş çalışmalarının kalıcı kaydı (job_run_details). Gece analizi ve maç öncesi yenileme bitince bir satır yazar; admin paneli her işin son çalışmalarını buradan okur. Redis'teki eski geçmiş (DailyForecastJob.HistoryKey) yalnızca tablo boşken geçiş için okunur (JobsController).
 * Fail-open: kayıt yazılamazsa iş başarısız sayılmaz, log'a düşer.
 */
public sealed class JobRunStore(AppDbContext db, ILogger<JobRunStore> logger)
{
    public async Task AddAsync(string job, DailyForecastRunResponse run)
    {
        try
        {
            db.JobRunDetails.Add(new JobRunDetails
            {
                Job = job,
                StartedAt = ToIstanbul(run.StartedAt),
                FinishedAt = ToIstanbul(run.FinishedAt),
                Force = run.Force,
                TriggeredBy = run.TriggeredBy,
                Total = run.Total,
                Generated = run.Generated,
                AlreadyCached = run.AlreadyCached,
                Failed = run.Failed.ToList(),
                FixtureIds = run.FixtureIds?.ToList() ?? []
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Run of job {Job} started at {StartedAt} could not be saved.", job, run.StartedAt);
        }
    }

    public async Task<IReadOnlyList<DailyForecastRunResponse>> RecentAsync(string job, int count, CancellationToken cancellationToken)
    {
        var rows = await db.JobRunDetails.AsNoTracking()
            .Where(x => x.Job == job)
            .OrderByDescending(x => x.StartedAt)
            .Take(count)
            .ToListAsync(cancellationToken);

        return rows.Select(x => new DailyForecastRunResponse(
            FromIstanbul(x.StartedAt), FromIstanbul(x.FinishedAt), x.Force, x.TriggeredBy,
            x.Total, x.Generated, x.AlreadyCached, x.Failed, x.FixtureIds)).ToList();
    }

    /*
     * "Günün popüler maçları": day gününde (İstanbul saati) başlayan SON gece analizi çalışmasının hazırladığı maçlar.
     * O gün çalışma yoksa boş. Fail-open: okunamazsa boş liste (liste filtresi boş görünür, uygulama çalışmaya devam eder).
     */
    public async Task<IReadOnlyList<int>> LatestPickedAsync(DateOnly day, CancellationToken cancellationToken)
    {
        try
        {
            // 23:45 çalışması ertesi günün seçimidir (MatchDay): pencere günün 00:00'ından Lead önce başlar.
            var (from, to) = MatchDay.RunWindow(day);

            return await db.JobRunDetails.AsNoTracking()
                .Where(x => x.Job == JobRunNames.DailyForecasts && x.StartedAt >= from && x.StartedAt < to)
                .OrderByDescending(x => x.StartedAt)
                .Select(x => x.FixtureIds)
                .FirstOrDefaultAsync(cancellationToken) ?? [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Picked matches for {Day} could not be read.", day);

            return [];
        }
    }

    // Entity zamanları İstanbul yerel saatidir (Kind = Unspecified); dönüştürücü DB'ye UTC yazar.
    private static DateTime ToIstanbul(DateTimeOffset value) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(value, IstanbulTime.Zone).DateTime, DateTimeKind.Unspecified);

    private static DateTimeOffset FromIstanbul(DateTime local)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);

        return new DateTimeOffset(unspecified, IstanbulTime.Zone.GetUtcOffset(unspecified));
    }
}