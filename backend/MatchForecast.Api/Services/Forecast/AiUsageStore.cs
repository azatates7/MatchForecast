using MatchForecast.Api.Observability;
using MatchForecast.Api.Options;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.AI;

namespace MatchForecast.Api.Services.Forecast;

// AI çağrılarının kaydı (ai_usages). ForecastService her tahmin çağrısından, GeminiAbsenceResearcher her aramadan sonra bir kez çağırır.
public interface IAiUsageStore
{
    Task RecordAsync(int fixtureId, AiCompletion? completion, int? failedStatusCode, TimeSpan duration, CancellationToken cancellationToken);

    // Tahmin modeliyle yapılan başka amaçlı çağrı (ör. AiUsagePurpose.SecondHalf); fiyatlandırma RecordAsync ile aynı.
    Task RecordPurposeAsync(int fixtureId, string purpose, AiCompletion? completion, int? failedStatusCode, TimeSpan duration, CancellationToken cancellationToken);

    /// <summary>
    /// Eksik oyuncu araması (Gemini + Google araması). completion null ise çağrı başarısızdır.
    /// </summary>
    Task RecordSearchAsync(int fixtureId, string model, AiCompletion? completion, int searchQueries, int? failedStatusCode,
        TimeSpan duration, CancellationToken cancellationToken);

    /// <summary>
    /// Bu ay (İstanbul takvimi) yapılan Google araması sorgusu sayısı (Absences:MonthlySearchLimit için).
    /// </summary>
    Task<int> SearchQueriesThisMonthAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Bugün (İstanbul takvimi) yapılan AI çağrısı sayısı: araştırma, tahmin ve ikinci yarı, başarısızlar dahil (Ai:DailyCallLimit için).
    /// Sohbet (Ask) sayılmaz; onun sınırı ayrıdır.
    /// </summary>
    Task<int> CallsTodayAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Bugün (İstanbul takvimi) sohbet için yapılan AI çağrısı sayısı (Ask:DailyCallLimit için).
    /// </summary>
    Task<int> AskCallsTodayAsync(CancellationToken cancellationToken);
}

public sealed class AiUsageStore(AppDbContext db, IOptions<AiOptions> aiOptions, IOptions<AbsencesOptions> absenceOptions,
    TimeProvider? clock = null) : IAiUsageStore
{
    // Saat tek yerden (DI: TimeProvider.System); testlerde doğrudan oluşturulursa sistem saati.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task RecordAsync(int fixtureId, AiCompletion? completion, int? failedStatusCode, TimeSpan duration, CancellationToken cancellationToken) =>
        RecordPurposeAsync(fixtureId, AiUsagePurpose.Forecast, completion, failedStatusCode, duration, cancellationToken);

    public async Task RecordPurposeAsync(int fixtureId, string purpose, AiCompletion? completion, int? failedStatusCode, TimeSpan duration,
        CancellationToken cancellationToken)
    {
        var ai = aiOptions.Value;
        var (provider, model) = ai.CurrentModel();
        var (inputPrice, outputPrice) = ai.CurrentPrices();

        await SaveAsync(new AiUsage
        {
            FixtureId = fixtureId,
            Purpose = purpose,
            Provider = provider,
            Model = model,
            Success = completion is not null,
            StatusCode = failedStatusCode,
            InputTokens = completion?.InputTokens,
            OutputTokens = completion?.OutputTokens,
            DurationMs = Milliseconds(duration),
            EstimatedCostUsd = Cost(completion?.InputTokens, inputPrice) + Cost(completion?.OutputTokens, outputPrice),
            CreatedAt = _clock.GetLocalNow().DateTime
        }, cancellationToken);
    }

    /*
     * Arama her zaman Gemini ile yapılır (tahmin sağlayıcısı başka olsa da): token fiyatı Ai:Gemini'den alınır.
     * Arama maliyeti: ayın ilk Absences:FreeSearchesPerMonth sorgusu ücretsiz, sonrası Absences:SearchPricePer1K / 1000.
     * Ay, kayıtların saat dilimine (İstanbul) göre hesaplanır; Google'ın sayaç sınırıyla birkaç saat kayabilir.
     */
    public async Task RecordSearchAsync(int fixtureId, string model, AiCompletion? completion, int searchQueries, int? failedStatusCode,
        TimeSpan duration, CancellationToken cancellationToken)
    {
        var gemini = aiOptions.Value.Gemini;
        var now = _clock.GetLocalNow().DateTime;
        searchQueries = Math.Max(0, searchQueries);

        await SaveAsync(new AiUsage
        {
            FixtureId = fixtureId,
            Purpose = AiUsagePurpose.Absences,
            Provider = "Gemini",
            Model = model,
            Success = completion is not null,
            StatusCode = failedStatusCode,
            InputTokens = completion?.InputTokens,
            OutputTokens = completion?.OutputTokens,
            SearchQueries = searchQueries,
            DurationMs = Milliseconds(duration),
            EstimatedCostUsd = Cost(completion?.InputTokens, gemini.InputPricePer1M)
                               + Cost(completion?.OutputTokens, gemini.OutputPricePer1M)
                               + await SearchCostAsync(searchQueries, now, cancellationToken),
            CreatedAt = now
        }, cancellationToken);
    }

    // Bu ay daha önce yapılan sorgular ücretsiz kotadan düşülür; yalnızca kotayı aşan kısım ücretlenir.
    private async Task<decimal> SearchCostAsync(int queries, DateTime now, CancellationToken cancellationToken)
    {
        var opt = absenceOptions.Value;
        if (queries == 0 || opt.SearchPricePer1K <= 0)
            return 0m;

        var usedThisMonth = await SearchQueriesSinceAsync(new DateTime(now.Year, now.Month, 1), cancellationToken);

        var free = Math.Max(0, opt.FreeSearchesPerMonth);
        var billable = Math.Max(0, usedThisMonth + queries - free) - Math.Max(0, usedThisMonth - free);

        return Math.Round(billable * opt.SearchPricePer1K / 1000m, 6);
    }

    public Task<int> SearchQueriesThisMonthAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetLocalNow().DateTime;

        return SearchQueriesSinceAsync(new DateTime(now.Year, now.Month, 1), cancellationToken);
    }

    public Task<int> CallsTodayAsync(CancellationToken cancellationToken)
    {
        var today = _clock.GetLocalNow().DateTime.Date;

        return db.AiUsages.AsNoTracking().CountAsync(x => x.CreatedAt >= today && x.Purpose != AiUsagePurpose.Ask, cancellationToken);
    }

    public Task<int> AskCallsTodayAsync(CancellationToken cancellationToken)
    {
        var today = _clock.GetLocalNow().DateTime.Date;

        return db.AiUsages.AsNoTracking().CountAsync(x => x.CreatedAt >= today && x.Purpose == AiUsagePurpose.Ask, cancellationToken);
    }

    private Task<int> SearchQueriesSinceAsync(DateTime from, CancellationToken cancellationToken) =>
        db.AiUsages.AsNoTracking().Where(x => x.CreatedAt >= from).SumAsync(x => x.SearchQueries, cancellationToken);

    private async Task SaveAsync(AiUsage usage, CancellationToken cancellationToken)
    {
        // Metrik veritabanı kaydından önce: kayıt başarısız olsa da çağrı yapılmış ve süresi / maliyeti oluşmuştur.
        AppMetrics.AiCall(usage.Provider, usage.Purpose, usage.Success, TimeSpan.FromMilliseconds(usage.DurationMs),
            usage.InputTokens, usage.OutputTokens, usage.EstimatedCostUsd);
        db.AiUsages.Add(usage);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Aynı scope'taki sonraki kayıt (ör. ForecastStore) bu başarısız satırı tekrar yazmaya çalışmasın.
            db.Entry(usage).State = EntityState.Detached;
            throw;
        }
    }

    private static int Milliseconds(TimeSpan duration) => (int)Math.Min(duration.TotalMilliseconds, int.MaxValue);

    // Fiyatlar 1M token başına USD'dir (Ai:{Provider}:InputPricePer1M / OutputPricePer1M).
    private static decimal Cost(int? tokens, decimal pricePer1M) =>
        tokens is null or <= 0 || pricePer1M <= 0 ? 0m : Math.Round(tokens.Value * pricePer1M / 1_000_000m, 6);
}