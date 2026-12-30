using MatchForecast.Common.Extensions;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.FootballSource;

namespace MatchForecast.Api.Controllers;

/*
 * AI kullanım ve tahmini maliyet raporu (tahmin üretimi ve eksik oyuncu araması; arama maliyeti dahil). Runs: art arda çağrılar zaman aralıklı satırlarda (toplu / tekil; bkz. AiUsageRuns). Yalnızca ai-usage.view yetkisi (Admin örtük olarak sahip) ile açılır; misafir ve normal kullanıcılar 403 alır.
 * Gruplama bellekte yapılır: CreatedAt İstanbul saatine dönüştürülerek okunur, gün sınırı DB'deki UTC'ye göre kaymaz.
 * Satır sayısı küçüktür (günde birkaç yüz çağrı, en fazla 90 gün).
 */
[ApiController]
[Route("api/ai-usage")]
[RequirePermission(PermissionKeys.AiUsageView)]
public sealed class AiUsageController(AppDbContext db, IOptions<AbsencesOptions> absenceOptions, ApiFootballQuotaTracker apiFootballQuota, BzzoiroClient bzzoiro, TimeProvider clock) : ControllerBase
{
    private const int MaxDays = 90;

    // Aynı türdeki çağrılar arası bu süreyi aşan boşluk yeni bir çalışma (satır) başlatır; en çok bu kadar çalışma listelenir (toplamlar etkilenmez).
    private static readonly TimeSpan RunGap = TimeSpan.FromMinutes(10);
    private const int MaxRuns = 300;

    /// <summary>
    /// Son {days} günün (bugün dahil) AI kullanımı. days 1–90 arası, varsayılan 30.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<AiUsageReportResponse>> Get([FromQuery] int days = 30, CancellationToken cancellationToken = default)
    {
        days = Math.Clamp(days, 1, MaxDays);
        var to = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var from = to.AddDays(1 - days);
        var fromTime = from.ToDateTime(TimeOnly.MinValue);

        var rows = await db.AiUsages.AsNoTracking()
            .Where(x => x.CreatedAt >= fromTime)
            .Select(x => new AiUsageRunRow(x.CreatedAt, x.FixtureId, x.Purpose, x.Provider, x.Model, x.Success, x.InputTokens, x.OutputTokens, x.SearchQueries, x.DurationMs, x.EstimatedCostUsd))
            .ToListAsync(cancellationToken);

        // Maç başına yalnızca son tahmin sayılır; çağrı ve maliyet toplamları bütün çağrıları kapsar.
        var lastForecasts = AiUsageRuns.LastForecasts(rows);
        var daily = rows
            .GroupBy(x => (Date: DateOnly.FromDateTime(x.CreatedAt), x.Purpose, x.Provider, x.Model))
            .Select(g => new AiUsageDailyResponse(
                g.Key.Date,
                g.Key.Purpose,
                g.Key.Provider,
                g.Key.Model,
                g.Count(),
                g.Count(x => !x.Success),
                g.Sum(x => (long)(x.InputTokens ?? 0)),
                g.Sum(x => (long)(x.OutputTokens ?? 0)),
                g.Sum(x => x.SearchQueries),
                g.Sum(x => x.EstimatedCostUsd),
                AiUsageRuns.Fixtures(g, lastForecasts)))
            .OrderByDescending(x => x.Date).ThenBy(x => x.Purpose).ThenBy(x => x.Provider).ThenBy(x => x.Model)
            .ToList();

        var totals = new AiUsageTotalsResponse(
            rows.Count,
            rows.Count(x => !x.Success),
            rows.Sum(x => (long)(x.InputTokens ?? 0)),
            rows.Sum(x => (long)(x.OutputTokens ?? 0)),
            rows.Sum(x => x.EstimatedCostUsd),
            rows.Count == 0 ? 0 : (int)rows.Average(x => x.DurationMs),
            rows.Sum(x => x.SearchQueries),
            lastForecasts.Count);

        // Aylık arama sayacı seçilen dönemden bağımsızdır (ör. 7 gün seçiliyken de ayın tamamı).
        var monthStart = new DateTime(to.Year, to.Month, 1);
        var monthSearches = await db.AiUsages.AsNoTracking().Where(x => x.CreatedAt >= monthStart).SumAsync(x => x.SearchQueries, cancellationToken);
        var opt = absenceOptions.Value;

        return new AiUsageReportResponse(from, to, totals, daily,
            new AiUsageSearchMonthResponse(monthSearches, Math.Max(0, opt.MonthlySearchLimit), Math.Max(0, opt.FreeSearchesPerMonth)),
            await apiFootballQuota.GetAsync(),
            await RequestsAsync(ApiFootballRequest.ApiFootball, fromTime, cancellationToken),
            AiUsageRuns.Build(rows, RunGap, MaxRuns),
            await bzzoiro.GetQuotaAsync(),
            await RequestsAsync(ApiFootballRequest.Bzzoiro, fromTime, cancellationToken) is { Requests: > 0 } used ? used : null);
    }

    private const int RecentRequests = 50;

    /*
     * Bir sağlayıcının istek özeti (ApiFootballRequestLog; kayıtlar 30 gün tutulur). Uç nokta grupları veritabanında, günlük sayılar yalnızca zaman ve başarı sütunu okunarak bellekte hesaplanır; son istekler ayrıca okunur.
     */
    private async Task<ApiFootballRequestsResponse> RequestsAsync(string source, DateTime fromTime, CancellationToken cancellationToken)
    {
        var rows = db.ApiFootballRequests.AsNoTracking().Where(x => x.Source == source && x.CreatedAt >= fromTime);

        var endpoints = (await rows
                .GroupBy(x => x.Endpoint)
                .Select(g => new { Endpoint = g.Key, Requests = g.Count(), Failures = g.Count(x => !x.Success), Duration = g.Average(x => (double)x.DurationMs) })
                .ToListAsync(cancellationToken))
            .Select(x => new ApiFootballEndpointResponse(x.Endpoint, x.Requests, x.Failures, (int)Math.Round(x.Duration)))
            .OrderByDescending(x => x.Requests).ThenBy(x => x.Endpoint)
            .ToList();

        // Güne göre bellekte gruplanır: CreatedAt İstanbul saatine dönüştürülerek okunur (DB'de UTC), gün sınırı kaymaz.
        var daily = (await rows.Select(x => new { x.CreatedAt, x.Success }).ToListAsync(cancellationToken))
            .GroupBy(x => DateOnly.FromDateTime(x.CreatedAt))
            .Select(g => new ApiFootballDailyResponse(g.Key, g.Count(), g.Count(x => !x.Success)))
            .OrderByDescending(x => x.Date)
            .ToList();

        var recent = (await rows.OrderByDescending(x => x.Id).Take(RecentRequests).ToListAsync(cancellationToken))
            .Select(x => new ApiFootballRequestResponse(new DateTimeOffset(DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Unspecified), IstanbulTime.Zone.GetUtcOffset(x.CreatedAt)), x.Endpoint, x.Query,
                x.StatusCode, x.Success, x.Error, x.DurationMs, x.Remaining))
            .ToList();

        var requests = endpoints.Sum(x => x.Requests);
        var average = requests == 0 ? 0 : (int)Math.Round(endpoints.Sum(x => (double)x.AverageDurationMs * x.Requests) / requests);

        return new ApiFootballRequestsResponse(requests, endpoints.Sum(x => x.Failures), average, endpoints, daily, recent);
    }
}