using MatchForecast.Api.Options;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.FootballSource;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Fixtures;

/*
 * Fikstür dosyasını API-Football'dan yeniler (AI kullanılmaz).
 * - Gün başına bir istek (fixtures?date=): bütün ligler ve kupalar aynı cevapta gelir; lig numarası ve sezon bilmek gerekmez. Yalnızca PopularLeagues'teki ligler ve popüler takımların maçları saklanır.
 * - Bugün ve yarın alınmaz: o günler zaten güncel maç listesinden okunur, dosyadaki eski saat kullanılmaz.
 * - Alınamayan günün maçları önceki dosyadan korunur ve gün MissingDays'e yazılır; güncelleme ertesi gün yeniden denenir. Hiç gün alınamazsa dosya değişmez.
 * - Dakikalık sınır (429) aşılırsa bir dakika beklenip bir kez daha denenir. Art arda iki gün alınamazsa (kota, plan, kesinti) durulur.
 */
public sealed class FixtureCalendarUpdater(
    IOddsProvider odds,
    FixtureCalendarStore store,
    ApiFootballQuotaTracker quota,
    FootballSources sources,
    AppDbContext db,
    IOptions<FixtureCalendarOptions> options,
    ILogger<FixtureCalendarUpdater> logger,
    TimeProvider clock)
{
    private const int FirstDayOffset = 2;
    private static readonly TimeSpan RateLimitDelay = TimeSpan.FromSeconds(61);

    /// <summary>
    /// Fikstürü yeniler ve dosyaya yazar.
    /// </summary>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Yazılan fikstür; hiçbir gün alınamadıysa null.</returns>
    public async Task<FixtureCalendar?> UpdateAsync(CancellationToken cancellationToken)
    {
        var opt = options.Value;
        var today = clock.GetIstanbulToday();
        var days = Enumerable.Range(FirstDayOffset, Math.Max(1, opt.DaysAhead - FirstDayOffset + 1)).Select(today.AddDays).ToList();
        var teams = await PopularTeamsAsync(cancellationToken);
        var matches = new List<MatchSummary>();
        var loaded = new HashSet<DateOnly>();
        var failures = 0;

        foreach (var day in days)
        {
            if (sources.Of(FootballDataGroup.Matches) == FootballSourceName.ApiFootball && await quota.GetAsync() is { } q && q.UpdatedAt.UtcDateTime.Date == clock.GetUtcNow().UtcDateTime.Date && q.Remaining <= opt.MinRemainingQuota)
            {
                logger.LogWarning("Fixture calendar update stopped at {Day}: {Remaining} API-Football requests left today.", day, q.Remaining);
                break;
            }

            if (loaded.Count + failures > 0)
                await Task.Delay(TimeSpan.FromMilliseconds(opt.DelayMs), clock, cancellationToken);

            if (await LoadDayAsync(day, cancellationToken) is not { } list)
            {
                if (++failures >= 2)
                    break;

                continue;
            }

            failures = 0;
            loaded.Add(day);
            matches.AddRange(list.Where(m => IsWanted(m, teams)));
        }

        if (loaded.Count == 0)
        {
            logger.LogError("Fixture calendar could not be updated: no day could be loaded.");

            return null;
        }

        var missing = days.Where(d => !loaded.Contains(d)).ToList();
        var fresh = matches.Select(m => m.Id).ToHashSet();
        // Alınan bir güne taşınmış maç eski günüyle ikinci kez yazılmaz.
        matches.AddRange((store.Read()?.Matches ?? []).Where(m => missing.Contains(IstanbulTime.LocalDate(m.Kickoff)) && !fresh.Contains(m.Id)));

        var calendar = new FixtureCalendar(clock.GetUtcNow(), days[0], days[^1], missing, matches.DistinctBy(m => m.Id).OrderBy(m => m.Kickoff).ThenBy(m => m.Id).ToList());
        store.Write(calendar);
        logger.LogInformation("Fixture calendar updated: {Matches} matches, {Loaded} of {Days} days loaded.", calendar.Matches.Count, loaded.Count, days.Count);

        return calendar;
    }

    private static bool IsWanted(MatchSummary m, IReadOnlySet<int> teams) =>
        !MatchStatus.IsFinished(m.Status)
        && (PopularLeagues.Rank(m) is not null || (m.HomeTeamId is { } h && teams.Contains(h)) || (m.AwayTeamId is { } a && teams.Contains(a)));

    private async Task<IReadOnlyList<MatchSummary>?> LoadDayAsync(DateOnly day, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await odds.GetDayFixturesAsync(day, cancellationToken);
            }
            catch (ForecastException ex) when (ex.StatusCode == StatusCodes.Status429TooManyRequests && attempt == 0)
            {
                await Task.Delay(RateLimitDelay, clock, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Fixtures of {Day} could not be loaded.", day);

                return null;
            }
        }
    }

    private async Task<IReadOnlySet<int>> PopularTeamsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await db.PopularTeams.AsNoTracking().Select(x => x.TeamId).ToListAsync(cancellationToken)).ToHashSet();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Popular teams could not be read; only popular leagues are kept in the fixture calendar.");

            return new HashSet<int>();
        }
    }
}
