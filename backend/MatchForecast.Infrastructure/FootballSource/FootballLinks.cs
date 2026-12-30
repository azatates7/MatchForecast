using System.Collections.Concurrent;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Infrastructure.FootballSource;

/*
 * İki kaynağın numara eşlemesi (football_links). Tablo ilk kullanımda belleğe alınır, yeni satırlar hem belleğe hem veritabanına yazılır.
 * Veritabanına ulaşılamazsa eşleme bellekte sürer ve istek bozulmaz; yazılamayan satırlar bir sonraki kayıtta yeniden denenir.
 */
public sealed class FootballLinks(IServiceScopeFactory scopes, TimeProvider clock, ILogger<FootballLinks> logger)
{
    private static readonly TimeSpan LoadRetry = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<(FootballLinkKind, int), FootballLink> _byBzzoiro = new();
    private readonly ConcurrentDictionary<(FootballLinkKind, int), FootballLink> _byCanonical = new();
    private readonly ConcurrentDictionary<(FootballLinkKind, int), FootballLink> _byApiFootball = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<FootballLink> _unsaved = [];
    private volatile bool _loaded;
    private volatile bool _hasBorn;
    private DateTimeOffset _retryAt = DateTimeOffset.MinValue;

    // API-Football'da bulunmadan (kendi numarasıyla) kaydedilmiş maç var mı ? Yoksa API-Football istekleri olduğu gibi geçer.
    public bool HasBornFixtures => _hasBorn;

    public int Count(FootballLinkKind kind) => _byBzzoiro.Keys.Count(k => k.Item1 == kind);

    public FootballLink? ByBzzoiro(FootballLinkKind kind, int id) => _byBzzoiro.GetValueOrDefault((kind, id));

    public FootballLink? ByCanonical(FootballLinkKind kind, int id) => _byCanonical.GetValueOrDefault((kind, id));

    public FootballLink? ByApiFootball(FootballLinkKind kind, int id) => _byApiFootball.GetValueOrDefault((kind, id));

    public List<FootballLink> UnlinkedFixtures(DateTimeOffset from, DateTimeOffset to) =>
        _byBzzoiro.Values.Where(x => x.Kind == FootballLinkKind.Fixture && x.ApiFootballId is null && x.Kickoff is { } k && k >= Local(from) && k <= Local(to)).ToList();

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_loaded || clock.GetUtcNow() < _retryAt)
            return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_loaded || clock.GetUtcNow() < _retryAt)
                return;

            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var link in await db.FootballLinks.AsNoTracking().ToListAsync(cancellationToken))
                Index(link);

            _loaded = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _retryAt = clock.GetUtcNow() + LoadRetry;
            logger.LogWarning(ex, "Football links could not be loaded; retried in {Minutes} min.", LoadRetry.TotalMinutes);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Yeni ya da değişen eşlemeleri kaydeder. Aynı kaydın ilk yazılan CanonicalId'si korunur.
    /// </summary>
    /// <param name="links">Kaydedilecek satırlar.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Kayıt bitince tamamlanır.</returns>
    public async Task SaveAsync(IReadOnlyCollection<FootballLink> links, CancellationToken cancellationToken)
    {
        if (links.Count == 0)
            return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var link in links)
            {
                var known = ByBzzoiro(link.Kind, link.BzzoiroId);
                // Aynı API-Football maçı ya da numara başka satırdaysa ikinci satır yazılmaz (tablo da izin vermez).
                if (known is null && (ByCanonical(link.Kind, link.CanonicalId) is not null || link.ApiFootballId is { } api && ByApiFootball(link.Kind, api) is not null))
                    continue;

                var row = known is null ? link : Merge(known, link);
                Index(row);
                _unsaved.Add(row);
            }

            await FlushAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (!_loaded)
            return;

        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var row in _unsaved.GroupBy(x => (x.Kind, x.BzzoiroId)).Select(g => g.Last()))
            {
                var stored = await db.FootballLinks.FindAsync([row.Kind, row.BzzoiroId], cancellationToken);
                if (stored is null)
                    db.FootballLinks.Add(row);
                else
                    db.Entry(stored).CurrentValues.SetValues(row);
            }

            await db.SaveChangesAsync(cancellationToken);
            _unsaved.Clear();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "{Count} football links could not be saved; retried with the next save.", _unsaved.Count);
        }
    }

    private static FootballLink Merge(FootballLink known, FootballLink link) => new()
    {
        Kind = known.Kind,
        BzzoiroId = known.BzzoiroId,
        CanonicalId = known.CanonicalId,
        ApiFootballId = link.ApiFootballId ?? known.ApiFootballId,
        Name = link.Name,
        AwayName = link.AwayName ?? known.AwayName,
        Country = link.Country ?? known.Country,
        Kickoff = link.Kickoff ?? known.Kickoff,
        CreatedAt = known.CreatedAt
    };

    private void Index(FootballLink link)
    {
        _byBzzoiro[(link.Kind, link.BzzoiroId)] = link;
        _byCanonical[(link.Kind, link.CanonicalId)] = link;
        if (link.ApiFootballId is { } api)
            _byApiFootball[(link.Kind, api)] = link;

        if (link.Kind == FootballLinkKind.Fixture && FootballIds.IsBzzoiro(link.CanonicalId))
            _hasBorn = true;
    }

    /// <summary>
    /// Verilen aralıkta kayıtlı tahmini olan API-Football numaralı maçlar. API-Football kapalıyken bile bu maçlar eski numarasıyla eşlenir.
    /// </summary>
    /// <param name="from">En erken başlama zamanı.</param>
    /// <param name="to">En geç başlama zamanı.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Maçlar; veritabanı okunamazsa boş liste.</returns>
    public async Task<List<SourceFixture>> StoredMatchesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var (start, end) = (Local(from), Local(to));
            var rows = await db.Forecasts.AsNoTracking()
                .Where(x => x.FixtureId < FootballIds.Offset && x.Kickoff >= start && x.Kickoff <= end)
                .Select(x => new { x.FixtureId, x.Kickoff, x.HomeTeam, x.AwayTeam })
                .ToListAsync(cancellationToken);

            return rows.DistinctBy(x => x.FixtureId).Select(x => new SourceFixture(x.FixtureId, FromLocal(x.Kickoff), null, x.HomeTeam, null, x.AwayTeam)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Stored forecasts could not be read for fixture matching.");

            return [];
        }
    }

    /// <summary>
    /// Kayıtlı tahminden maçın başlama zamanı.
    /// </summary>
    /// <param name="fixtureId">Uygulamadaki maç numarası.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Başlama zamanı; tahmin yoksa ya da okunamazsa null.</returns>
    public async Task<DateTimeOffset?> StoredKickoffAsync(int fixtureId, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var kickoff = await db.Forecasts.AsNoTracking().Where(x => x.FixtureId == fixtureId).Select(x => (DateTime?)x.Kickoff).FirstOrDefaultAsync(cancellationToken);

            return kickoff is { } k ? FromLocal(k) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Stored kickoff of fixture {FixtureId} could not be read.", fixtureId);

            return null;
        }
    }

    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public static DateTime Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, Istanbul).DateTime;

    private static DateTimeOffset FromLocal(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), Istanbul.GetUtcOffset(time));
}
