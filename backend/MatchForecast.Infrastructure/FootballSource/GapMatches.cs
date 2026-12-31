using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using MatchForecast.Infrastructure.Redis;

namespace MatchForecast.Infrastructure.FootballSource;

/// <summary>
/// Bzzoiro'da olmayan, API-Football'dan alınmış maç.
/// </summary>
/// <param name="Id">API-Football maç numarası.</param>
/// <param name="Kickoff">Başlama zamanı.</param>
/// <param name="Item">API-Football "fixtures" öğesi (JSON); kadro zamanından sonra olay, ilk 11, istatistik ve oyuncu puanlarını da içerir.</param>
/// <param name="Odds">Oran cevabı (JSON dizisi); henüz sorulmadıysa null.</param>
/// <param name="Injuries">Eksik oyuncu cevabı (JSON dizisi); henüz sorulmadıysa null.</param>
/// <param name="DetailAt">Maçın kendisinin son sorulduğu an; yalnızca günün listesinden biliniyorsa null.</param>
public sealed record GapMatch(int Id, DateTimeOffset Kickoff, string Item, string? Odds = null, string? Injuries = null, DateTimeOffset? DetailAt = null);

/// <summary>
/// Bir günün eklenen maçları.
/// </summary>
/// <param name="ListedAt">Günün listesinin API-Football'dan son başarılı alındığı an.</param>
/// <param name="Matches">Eklenen maçlar.</param>
public sealed record GapDay(DateTimeOffset ListedAt, IReadOnlyList<GapMatch> Matches);

/*
 * Bzzoiro'nun kapsamadığı maçlar (ör. Türkiye Süper Kupa): yalnızca Teams'teki takımların, yalnızca Days'teki günlerdeki maçları API-Football'dan eklenir.
 * Kullanıcı istekleri buradaki kayıttan karşılanır, API-Football'a gitmez; kaydı yalnızca GapMatchUpdater kendi zamanlarında yeniler. Kayıt Redis'te durur, yeniden başlatmada istek tekrarlanmaz.
 */
public sealed class GapMatches(IRedisCacheService cache)
{
    // Galatasaray, Fenerbahçe, Trabzonspor, Muş Sport Kulübü (API-Football takım numaraları).
    public static readonly IReadOnlySet<int> Teams = new HashSet<int> { 645, 611, 998, 6536 };

    // Şimdilik yalnızca bu günler; başka gün gerekirse buraya eklenir.
    public static readonly IReadOnlyList<DateOnly> Days = [new(2027, 1, 4), new(2027, 1, 5)];

    private static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    private static readonly TimeSpan FallbackTtl = TimeSpan.FromDays(1);
    private readonly ConcurrentDictionary<DateOnly, GapDay> _days = new();
    private volatile bool _loaded;

    public GapDay? Day(DateOnly date) => _days.GetValueOrDefault(date);

    public GapMatch? Find(int fixtureId) => _days.Values.SelectMany(d => d.Matches).FirstOrDefault(m => m.Id == fixtureId);

    public async Task EnsureLoadedAsync()
    {
        if (!_loaded)
            await LoadAsync();
    }

    public async Task LoadAsync()
    {
        foreach (var day in Days)
            if (await cache.GetAsync<GapDay>(CacheKeys.GapDay(day)) is { } stored)
                _days[day] = stored;

        _loaded = true;
    }

    public async Task SaveAsync(DateOnly date, GapDay day)
    {
        _days[date] = day;
        await cache.SetAsync(CacheKeys.GapDay(date), day, Keep);
    }

    /// <summary>
    /// Tek maça ait isteğin cevabı.
    /// </summary>
    /// <param name="route">API-Football uç noktası.</param>
    /// <param name="fixtureId">Maç numarası.</param>
    /// <returns>"response" dizisi (bilgi henüz yoksa boş); maç burada değilse ya da uç nokta maça ait değilse null.</returns>
    public JsonArray? Answer(string route, int fixtureId)
    {
        if (Find(fixtureId) is not { } match)
            return null;

        return route switch
        {
            "fixtures/events" => Part(match, "events"),
            "fixtures/lineups" => Part(match, "lineups"),
            "fixtures/statistics" => Part(match, "statistics"),
            "fixtures/players" => Part(match, "players"),
            "odds" => Array(match.Odds),
            "injuries" => Array(match.Injuries),
            _ => null
        };
    }

    public static JsonObject Item(GapMatch match) => JsonNode.Parse(match.Item)!.AsObject();

    private static JsonArray Part(GapMatch match, string name) => Item(match)[name]?.DeepClone() as JsonArray ?? [];

    private static JsonArray Array(string? json) => json is null ? [] : JsonNode.Parse(json) as JsonArray ?? [];

    /*
     * Eklenen maçın takımı ya da ligi için, Bzzoiro'da karşılığı olmayan istek (ör. Süper Kupa puan durumu, Muş Sport kadrosu): API-Football cevabı bir gün saklanır, tekrar sorulmaz.
     */
    public bool IsRelated(IReadOnlyDictionary<string, string> query)
    {
        var ids = _days.Values.SelectMany(d => d.Matches).Select(m => BzzoiroFootball.ApiFixture(Item(m))).OfType<SourceFixture>().ToList();
        bool Has(string name, Func<int, bool> known) =>
            query.TryGetValue(name, out var text) && text.Split('-').Any(x => int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && known(id));

        return ids.Count > 0 && (Has("league", id => ids.Any(m => m.LeagueId == id)) || Has("team", IsTeam) || Has("h2h", IsTeam));

        bool IsTeam(int id) => ids.Any(m => m.HomeId == id || m.AwayId == id);
    }

    public Task<string?> FallbackAsync(string path) => cache.GetAsync<string>(CacheKeys.GapFallback(path));

    public Task SaveFallbackAsync(string path, string body) => cache.SetAsync(CacheKeys.GapFallback(path), body, FallbackTtl);
}
