using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatchForecast.Common.Extensions;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;

namespace MatchForecast.Infrastructure.FootballSource;

/*
 * GapMatches kaydını API-Football'dan yeniler; bu maçlar için API-Football'a yalnızca buradan gidilir. Maçlar Bzzoiro'dan okunmuyorsa hiç istek yapmaz.
 * 1. Gece (00:05'ten sonra): günün listesi. Maç bulunduysa liste bir daha sorulmaz, bulunmadıysa ertesi gece denenir. Maç günü gecesi oran ve eksikler alınır (maç başına birer istek).
 * 2. Kadro zamanı (başlamadan LineupLead önce): maç ve ilk 11, ayrıca oran. İlk 11 henüz yoksa başlama saatine kadar 5 dakikada bir.
 * 3. Maç başlayınca bitene kadar 5 dakikada bir: dakika, skor, olaylar, istatistik ve puanlar tek istekte.
 * Maç bu sırada Bzzoiro'ya eklenirse kayıttan çıkarılır ve istekler durur.
 */
public sealed class GapMatchUpdater(GapMatches gaps, FootballSources sources, BzzoiroFootball bzzoiro, FootballLinks links, IHttpClientFactory clients, IRedisCacheService cache,
    TimeProvider clock, ILogger<GapMatchUpdater> logger)
{
    public const string HttpClientName = "football-gap";
    // Maç öncesi yenileme 45 dk kala ilk 11'i okur; kayıt ondan önce hazır olur.
    public static readonly TimeSpan LineupLead = TimeSpan.FromMinutes(50);
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    // Dakikalık tarama birkaç saniye erken gelirse güncelleme 6. dakikaya kalmasın.
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxDuration = TimeSpan.FromHours(5);
    // Başarısız gece isteği bu süre yeniden denenmez.
    private static readonly TimeSpan RetryPause = TimeSpan.FromMinutes(30);
    // Gece işi (00:15) başlamadan hazır olsun.
    private static readonly TimeOnly NightStart = new(0, 5);
    private static readonly TimeOnly NightEnd = new(6, 0);
    private static readonly HashSet<string> Over = ["FT", "AET", "PEN", "AWD", "WO", "CANC", "ABD", "PST"];

    private readonly ConcurrentDictionary<DateOnly, DateTimeOffset> _pausedUntil = [];

    private bool Active => sources.Of(FootballDataGroup.Matches) == FootballSourceName.Bzzoiro;

    /// <summary>
    /// Gece saatini beklemeden kontrol eder (yönetim paneli). Maçı zaten bulunmuş gün yeniden sorulmaz; geçmiş güne bakılmaz.
    /// </summary>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Günlerin durumu.</returns>
    public async Task<FootballGapResponse> CheckNowAsync(CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        await RunAsync(cancellationToken, force: true);
        var status = await StatusAsync();

        return status with { Days = status.Days.Select(d => d with { Failed = _pausedUntil.TryGetValue(d.Date, out var until) && until >= started + RetryPause }).ToList() };
    }

    public async Task<FootballGapResponse> StatusAsync()
    {
        await gaps.LoadAsync();

        return new FootballGapResponse(Active, GapMatches.Days.Select(date => new FootballGapDayResponse(date, gaps.Day(date)?.ListedAt, false,
            (gaps.Day(date)?.Matches ?? []).Select(Describe).OfType<FootballGapMatchResponse>().ToList())).ToList());
    }

    private static FootballGapMatchResponse? Describe(GapMatch match)
    {
        var item = GapMatches.Item(match);

        return BzzoiroFootball.ApiFixture(item) is { } f
            ? new FootballGapMatchResponse(f.Id, f.Home, f.Away, f.League ?? "", f.Kickoff, match.Odds is not (null or "[]"), (item["lineups"] as JsonArray)?.Count >= 2)
            : null;
    }

    public async Task RunAsync(CancellationToken cancellationToken, bool force = false)
    {
        var now = clock.GetIstanbulNow();
        if (!Active || DateOnly.FromDateTime(now.DateTime) > GapMatches.Days.Max().AddDays(1))
            return;

        // Birden çok uygulama örneğinde istek bir kez gitsin; diğer örnekler kaydı Redis'ten okur.
        await gaps.LoadAsync();
        var handle = await cache.AcquireLockAsync(CacheKeys.GapLock, TimeSpan.FromMinutes(2));
        if (!handle.Acquired)
            return;

        try
        {
            await gaps.LoadAsync();
            foreach (var date in GapMatches.Days)
            {
                await ListAsync(date, now, force, cancellationToken);
                await ExtrasAsync(date, now, cancellationToken);
            }

            await DetailsAsync(now, cancellationToken);
        }
        finally
        {
            if (handle.Token is { } token)
                await cache.ReleaseLockAsync(CacheKeys.GapLock, token);
        }
    }

    private async Task ListAsync(DateOnly date, DateTimeOffset now, bool force, CancellationToken cancellationToken)
    {
        var (today, time) = (DateOnly.FromDateTime(now.DateTime), TimeOnly.FromDateTime(now.DateTime));
        var known = gaps.Day(date);
        // Maç günü gece kaçırıldıysa (ör. sunucu kapalıydı) gün içinde de alınır.
        var waiting = time < NightStart || time >= NightEnd && today < date || known is not null && IstanbulTime.LocalDate(known.ListedAt) == today
            || _pausedUntil.TryGetValue(date, out var until) && now < until;
        if (today > date || known?.Matches.Count > 0 || waiting && !force)
            return;

        if (await ReadAsync($"fixtures?date={date:yyyy-MM-dd}&timezone=Europe%2FIstanbul", cancellationToken) is not { } items)
        {
            _pausedUntil[date] = now + RetryPause;

            return;
        }

        _pausedUntil.TryRemove(date, out _);
        var found = new List<GapMatch>();
        foreach (var item in items.OfType<JsonObject>())
            if (BzzoiroFootball.ApiFixture(item) is { } fixture && (GapMatches.Teams.Contains(fixture.HomeId ?? 0) || GapMatches.Teams.Contains(fixture.AwayId ?? 0))
                && !await InBzzoiroAsync(fixture, cancellationToken))
                found.Add(new GapMatch(fixture.Id, fixture.Kickoff, item.ToJsonString()));

        await gaps.SaveAsync(date, new GapDay(now, found));
        await cache.RemoveAsync(CacheKeys.Fixtures(date));
        logger.LogInformation("{Count} matches missing in Bzzoiro were added from API-Football for {Date}.", found.Count, date);
    }

    private async Task ExtrasAsync(DateOnly date, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (DateOnly.FromDateTime(now.DateTime) != date || TimeOnly.FromDateTime(now.DateTime) < NightStart)
            return;

        foreach (var match in (gaps.Day(date)?.Matches ?? []).Where(m => m.Odds is null && now < m.Kickoff - LineupLead).ToList())
        {
            if (await DropIfCoveredAsync(match, cancellationToken))
                continue;

            // Alınamayan bilgi boş sayılır: kadro zamanında oran zaten yeniden sorulur.
            await ReplaceAsync(match with
            {
                Odds = await ReadTextAsync($"odds?fixture={match.Id}", cancellationToken),
                Injuries = await ReadTextAsync($"injuries?fixture={match.Id}", cancellationToken)
            });
        }
    }

    private async Task DetailsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var due = new List<GapMatch>();
        foreach (var match in GapMatches.Days.SelectMany(d => gaps.Day(d)?.Matches ?? []).Where(m => IsDue(m, now)).ToList())
            if (!await DropIfCoveredAsync(match, cancellationToken))
                due.Add(match);

        if (due.Count == 0)
            return;

        // "ids" cevabı olay, ilk 11, istatistik ve oyuncu puanlarını da içerir; maçların hepsi tek istektir.
        var items = (await ReadAsync($"fixtures?ids={string.Join('-', due.Select(m => m.Id))}&timezone=Europe%2FIstanbul", cancellationToken) ?? []).OfType<JsonObject>().ToList();
        foreach (var match in due)
        {
            var item = items.Find(i => BzzoiroFootball.ApiFixture(i)?.Id == match.Id);
            // Kadro zamanındaki ilk istekte oran da yenilenir.
            var odds = match.DetailAt is null && now < match.Kickoff ? await ReadTextAsync($"odds?fixture={match.Id}", cancellationToken) : null;
            await ReplaceAsync(match with
            {
                Item = item?.ToJsonString() ?? match.Item,
                Kickoff = item is null ? match.Kickoff : BzzoiroFootball.ApiFixture(item)!.Kickoff,
                Odds = odds is null or "[]" ? match.Odds : odds,
                DetailAt = now
            });
        }
    }

    /// <summary>
    /// Maçın kendisi şimdi sorulmalı mı.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="now">Şimdi.</param>
    /// <returns>Sorulmalıysa true.</returns>
    public static bool IsDue(GapMatch match, DateTimeOffset now)
    {
        if (now < match.Kickoff - LineupLead || now > match.Kickoff + MaxDuration)
            return false;

        var item = GapMatches.Item(match);
        if (item["fixture"]?["status"]?["short"]?.GetValue<string>() is { } status && Over.Contains(status))
            return false;

        if (match.DetailAt is not { } last)
            return true;

        var waited = now - last >= Interval - Slack;
        if (now >= match.Kickoff)
            return waited || last < match.Kickoff;

        return waited && (item["lineups"] as JsonArray)?.Count is not >= 2;
    }

    private async Task<bool> DropIfCoveredAsync(GapMatch match, CancellationToken cancellationToken)
    {
        if (BzzoiroFootball.ApiFixture(GapMatches.Item(match)) is not { } fixture || !await InBzzoiroAsync(fixture, cancellationToken))
            return false;

        await UpdateDayAsync(match.Id, null);
        logger.LogInformation("Fixture {FixtureId} is now in Bzzoiro; API-Football is no longer used for it.", match.Id);

        return true;
    }

    // Bzzoiro'ya ulaşılamıyorsa maç yok sayılır: eldeki kayıt silinmez.
    private async Task<bool> InBzzoiroAsync(SourceFixture fixture, CancellationToken cancellationToken)
    {
        try
        {
            await links.LoadAsync(cancellationToken);

            return await bzzoiro.HasMatchAsync(fixture, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Bzzoiro could not be checked for fixture {FixtureId}.", fixture.Id);

            return false;
        }
    }

    private Task ReplaceAsync(GapMatch match) => UpdateDayAsync(match.Id, match);

    private async Task UpdateDayAsync(int fixtureId, GapMatch? match)
    {
        foreach (var date in GapMatches.Days)
            if (gaps.Day(date) is { } day && day.Matches.Any(m => m.Id == fixtureId))
                await gaps.SaveAsync(date, day with { Matches = day.Matches.Select(m => m.Id == fixtureId ? match : m).OfType<GapMatch>().ToList() });

        foreach (var key in new[] { CacheKeys.Fixture(fixtureId), CacheKeys.Odds(fixtureId), CacheKeys.Injuries(fixtureId), CacheKeys.Lineups(fixtureId) })
            await cache.RemoveAsync(key);
    }

    private async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken) => (await ReadAsync(path, cancellationToken) ?? []).ToJsonString();

    private async Task<JsonArray?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await clients.CreateClient(HttpClientName).GetAsync(path, cancellationToken);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            // API-Football hataları 200 ile "errors" alanında döner.
            if (ApiFootballRequestLog.ErrorsOf(body) is { } error)
                throw new HttpRequestException(error);

            return JsonNode.Parse(body)?["response"] as JsonArray;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Match missing in Bzzoiro could not be read from API-Football.");

            return null;
        }
    }
}

// GapMatchUpdater'ı dakikada bir çalıştırır; istek yalnızca zamanı gelen maç varsa gider.
public sealed class GapMatchWorker(GapMatchUpdater updater, TimeProvider clock, ILogger<GapMatchWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        try
        {
            do
            {
                try
                {
                    await updater.RunAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Matches missing in Bzzoiro could not be updated.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Uygulama kapanıyor.
        }
    }
}
