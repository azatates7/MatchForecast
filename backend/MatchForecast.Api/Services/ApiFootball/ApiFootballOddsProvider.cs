using System.Globalization;
using System.Text.Json;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Api.Options;
using Microsoft.Extensions.Options;
using MatchForecast.Api.Services.Redis;

namespace MatchForecast.Api.Services.ApiFootball;

// API-Football (api-sports.io v3) üzerinden fikstürleri ve maç öncesi oranları çeker; kota için sonuçlar Redis'te önbelleğe alınır.
public sealed class ApiFootballOddsProvider(
    HttpClient http,
    IRedisCacheService cache,
    IOptions<OddsProviderOptions> options,
    ILogger<ApiFootballOddsProvider> logger) : IOddsProvider
{
    private readonly OddsProviderOptions _opt = options.Value;
    private TimeSpan CacheTtl => TimeSpan.FromMinutes(_opt.CacheMinutes);
    private static readonly TimeSpan LiveCacheTtl = TimeSpan.FromMinutes(1);

    // API-Football maç öncesi oranları yaklaşık 3 saatte bir günceller; 1 saat hem güncel hem kotaya dost.
    private static readonly TimeSpan OddsCacheTtl = TimeSpan.FromHours(1);

    // Kadro sezon içinde nadiren değişir (transfer dönemi dışında); takım başına haftada bir istek yeterli.
    // Boş kadro (ör. alt lig, veri yok) daha kısa tutulur ki sonradan eklenirse geç kalınmasın.
    private static readonly TimeSpan SquadCacheTtl = TimeSpan.FromDays(7);
    private static readonly TimeSpan EmptySquadCacheTtl = TimeSpan.FromDays(1);

    // Teknik direktör kadro gibi seyrek değişir. Resmi 11 açıklanınca değişmez (6 saat); açıklanmadıysa 5 dk sonra yeniden sorulur.
    private static readonly TimeSpan CoachCacheTtl = TimeSpan.FromDays(7);
    private static readonly TimeSpan LineupCacheTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan EmptyLineupCacheTtl = TimeSpan.FromMinutes(5);

    public async Task<IReadOnlyList<MatchSummary>> GetMatchesAsync(DateOnly date, CancellationToken ct)
    {
        var key = $"fixtures:{date:yyyy-MM-dd}";
        var cached = await cache.GetAsync<List<MatchSummary>>(key);
        if (cached is not null)
            return cached;

        var tz = Uri.EscapeDataString(_opt.Timezone);
        using var doc = await GetAsync($"fixtures?date={date:yyyy-MM-dd}&timezone={tz}", ct);
        var list = doc.RootElement.GetProperty("response")
            .EnumerateArray()
            .Select(ParseFixture)
            .Where(m => !MatchStatus.IsFinished(m.Status))
            .Where(m => !MatchStatus.IsStaleNotStarted(m.Status, m.Kickoff, DateTimeOffset.Now))
            .OrderBy(m => m.Kickoff)
            .ToList();

        // Canlı maç varsa dakika bilgisi eskimesin diye kısa önbellek; yoksa normal süre.
        await cache.SetAsync(key, list, list.Any(m => MatchStatus.IsLive(m.Status)) ? LiveCacheTtl : CacheTtl);
        return list;
    }

    public async Task<IReadOnlyList<MatchSummary>> GetPopularMatchesAsync(DateOnly date, int count, CancellationToken ct)
    {
        var all = await GetMatchesAsync(date, ct);
        // Önce popüler ligler (PopularLeagues sırasıyla, ülke + lig adına göre), sonra diğerleri başlama saatine göre.
        return all
            .OrderBy(m => PopularLeagues.Rank(m) ?? int.MaxValue)
            .ThenBy(m => m.Kickoff)
            .Take(count)
            .ToList();
    }

    public async Task<MatchSummary?> GetMatchAsync(int fixtureId, CancellationToken ct)
    {
        var key = $"fixture:{fixtureId}";
        var cached = await cache.GetAsync<MatchSummary>(key);
        if (cached is not null)
            return cached;

        var tz = Uri.EscapeDataString(_opt.Timezone);
        using var doc = await GetAsync($"fixtures?id={fixtureId}&timezone={tz}", ct);
        var items = doc.RootElement.GetProperty("response");
        if (items.GetArrayLength() == 0)
            return null;

        var match = ParseFixture(items[0]);
        await cache.SetAsync(key, match, CacheTtl);
        return match;
    }

    // Oran yoksa (ör. alt lig, çok uzak tarih) boş sonuç da önbelleğe alınır; aynı maç için tekrar tekrar istek yapılmaz.
    public async Task<MarketOdds?> GetMarketOddsAsync(int fixtureId, CancellationToken ct)
    {
        var key = $"odds:v1:{fixtureId}";
        var cached = await cache.GetAsync<MarketOdds>(key);
        if (cached is not null)
            return cached.Bookmakers == 0 ? null : cached;

        using var doc = await GetAsync($"odds?fixture={fixtureId}", ct);
        var odds = MarketOddsParser.Parse(doc.RootElement);
        await cache.SetAsync(key, odds, OddsCacheTtl);
        return odds.Bookmakers == 0 ? null : odds;
    }

    public async Task<IReadOnlyList<SquadPlayer>> GetSquadAsync(int teamId, CancellationToken ct)
    {
        var key = $"squad:v1:{teamId}";
        var cached = await cache.GetAsync<List<SquadPlayer>>(key);
        if (cached is not null)
            return cached;

        using var doc = await GetAsync($"players/squads?team={teamId}", ct);
        var squad = ParseSquad(doc.RootElement);
        await cache.SetAsync(key, squad, squad.Count == 0 ? EmptySquadCacheTtl : SquadCacheTtl);
        return squad;
    }

    public async Task<string?> GetCoachAsync(int teamId, CancellationToken ct)
    {
        var key = $"coach:v1:{teamId}";
        var cached = await cache.GetAsync<CachedCoach>(key);
        if (cached is not null)
            return cached.Name;

        using var doc = await GetAsync($"coachs?team={teamId}", ct);
        var name = ParseCoach(doc.RootElement, teamId);
        await cache.SetAsync(key, new CachedCoach(name), name is null ? EmptySquadCacheTtl : CoachCacheTtl);
        return name;
    }

    // Önbellekte "bulunamadı" ile "hiç sorulmadı" ayrılsın diye sarmalanır.
    private sealed record CachedCoach(string? Name);

    /*
     * /coachs?team= o takımda çalışmış (eski dahil) teknik direktörleri döndürür. Şu anki: kariyerinde bu takım için bitiş tarihi (end) boş olan; birden fazlaysa başlangıcı en yeni olan. Kariyer bilgisi yoksa üst düzey "team" bu takımsa o.
     */
    public static string? ParseCoach(JsonElement root, int teamId)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return null;

        static int? TeamId(JsonElement e) =>
            e.TryGetProperty("team", out var t) && t.ValueKind == JsonValueKind.Object ? OptionalInt(t, "id") : null;

        (string? Name, string Start) best = (null, "");
        foreach (var c in response.EnumerateArray())
        {
            var name = OptionalString(c, "name")?.Trim();
            if (string.IsNullOrEmpty(name))
                continue;

            string? start = null;
            if (c.TryGetProperty("career", out var career) && career.ValueKind == JsonValueKind.Array && career.GetArrayLength() > 0)
            {
                foreach (var stint in career.EnumerateArray())
                    if (TeamId(stint) == teamId && (!stint.TryGetProperty("end", out var end) || end.ValueKind == JsonValueKind.Null))
                        start ??= OptionalString(stint, "start") ?? "";
            }
            else if (TeamId(c) == teamId)
                start = "";

            if (start is not null && (best.Name is null || string.CompareOrdinal(start, best.Start) > 0))
                best = (name, start);
        }
        return best.Name;
    }

    public async Task<IReadOnlyList<TeamLineup>> GetLineupsAsync(int fixtureId, CancellationToken ct)
    {
        var key = $"lineups:v1:{fixtureId}";
        var cached = await cache.GetAsync<List<TeamLineup>>(key);
        if (cached is not null)
            return cached;

        using var doc = await GetAsync($"fixtures/lineups?fixture={fixtureId}", ct);
        var lineups = ParseLineups(doc.RootElement);
        await cache.SetAsync(key, lineups, lineups.Count == 0 ? EmptyLineupCacheTtl : LineupCacheTtl);
        return lineups;
    }

    // response[] { team { name }, coach { name }, formation, startXI[] { player { id, name, number, pos } } }. 11 oyuncusu olmayan (eksik/bozuk) kadro atlanır. Fotoğraf API'nin oyuncu görseli adresinden kurulur.
    public static List<TeamLineup> ParseLineups(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return [];

        var result = new List<TeamLineup>();
        foreach (var t in response.EnumerateArray())
        {
            var team = t.TryGetProperty("team", out var te) && te.ValueKind == JsonValueKind.Object ? OptionalString(te, "name") : null;
            if (string.IsNullOrWhiteSpace(team) || !t.TryGetProperty("startXI", out var xi) || xi.ValueKind != JsonValueKind.Array)
                continue;
            var players = xi.EnumerateArray()
                .Select(x => x.TryGetProperty("player", out var p) && p.ValueKind == JsonValueKind.Object ? p : default)
                .Where(p => p.ValueKind == JsonValueKind.Object && OptionalString(p, "name") is { Length: > 0 })
                .Select(p =>
                {
                    var id = OptionalInt(p, "id");
                    return new LineupPlayer(OptionalString(p, "name")!.Trim(), OptionalInt(p, "number"), LineupPosition(OptionalString(p, "pos")),
                        id, id is { } i ? $"https://media.api-sports.io/football/players/{i}.png" : null);
                })
                .ToList();
            if (players.Count != 11)
                continue;
            var coach = t.TryGetProperty("coach", out var c) && c.ValueKind == JsonValueKind.Object ? OptionalString(c, "name")?.Trim() : null;
            result.Add(new TeamLineup(team.Trim(), OptionalString(t, "formation")?.Trim(), players, TeamLineup.Official,
                string.IsNullOrEmpty(coach) ? null : coach));
        }
        return result;
    }

    private static string? LineupPosition(string? pos) => pos?.Trim().ToUpperInvariant() switch
    {
        "G" => SquadPlayer.Goalkeeper,
        "D" => SquadPlayer.Defender,
        "M" => SquadPlayer.Midfielder,
        "F" => SquadPlayer.Attacker,
        _ => null
    };

    // response[0].players[] { id, name, number, position, photo }; id'si veya adı olmayan oyuncu atlanır.
    public static List<SquadPlayer> ParseSquad(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return [];

        return response.EnumerateArray()
            .Where(team => team.TryGetProperty("players", out var p) && p.ValueKind == JsonValueKind.Array)
            .SelectMany(team => team.GetProperty("players").EnumerateArray())
            .Where(p => p.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number
                        && p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
            .Select(p => new SquadPlayer(
                p.GetProperty("id").GetInt32(),
                p.GetProperty("name").GetString()!.Trim(),
                SquadPlayer.NormalizePosition(OptionalString(p, "position")),
                OptionalInt(p, "number"),
                OptionalString(p, "photo") is { } photo && photo.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? photo : null))
            .Where(p => p.Name.Length > 0)
            .DistinctBy(p => p.Id)
            .ToList();
    }

    private static string? OptionalString(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private async Task<JsonDocument> GetAsync(string path, CancellationToken ct)
    {
        using var res = await http.GetAsync(path, ct);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogError("API-Football HTTP request to {Path} failed with status code {StatusCode}", path, (int)res.StatusCode);
            throw new ForecastException(Lang.T($"API-Football HTTP {(int)res.StatusCode} döndü.", $"API-Football returned HTTP {(int)res.StatusCode}."));
        }

        var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

        // API-Football hataları 200 ile "errors" alanında döner (hatalı anahtar, kota, plan kısıtı vb.)
        if (doc.RootElement.TryGetProperty("errors", out var errors) && HasItems(errors))
        {
            var msg = errors.GetRawText();
            var known = KnownError(errors);
            doc.Dispose();
            logger.LogWarning("API-Football error for {Path}: {Errors}", path, msg);
            throw known ?? new ForecastException(Lang.T($"API-Football hatası: {msg}", $"API-Football error: {msg}"));
        }
        return doc;
    }

    /*
     * Uygulama arızası olmayan, beklenen API-Football hataları 5xx yerine 4xx döner; böylece hata maili tetiklenmez
     * (ExceptionMiddleware yalnızca 5xx'i mailler) ve kullanıcı anlaşılır bir mesaj görür.
     * - plan: ücretsiz plan bu tarihi vermiyor (ör. yarından sonrası) → 400.
     * - requests: günlük istek kotası doldu → 429 (kota uyarısını ApiFootballQuotaTracker ayrıca, günde bir kez mailler).
     * - rateLimit: dakikalık sınır aşıldı → 429.
     */
    private static ForecastException? KnownError(JsonElement errors)
    {
        if (errors.ValueKind != JsonValueKind.Object)
            return null;
        if (errors.TryGetProperty("plan", out _))
            return new ForecastException(Lang.T(
                "Bu tarihin maçları API-Football planında açık değil; yalnızca yakın tarihler görüntülenebilir.",
                "Matches for this date are not available on the API-Football plan; only nearby dates can be viewed."),
                StatusCodes.Status400BadRequest);
        if (errors.TryGetProperty("requests", out _))
            return new ForecastException(Lang.T(
                "API-Football günlük istek kotası doldu; maç listesi kota yenilenince tekrar alınabilir.",
                "The API-Football daily request quota is exhausted; matches can be loaded again once it resets."),
                StatusCodes.Status429TooManyRequests);
        if (errors.TryGetProperty("rateLimit", out _))
            return new ForecastException(Lang.T(
                "API-Football'a kısa sürede çok fazla istek gönderildi; biraz sonra tekrar deneyin.",
                "Too many requests were sent to API-Football in a short time; please try again shortly."),
                StatusCodes.Status429TooManyRequests);
        return null;
    }

    private static bool HasItems(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => e.GetArrayLength() > 0,
        JsonValueKind.Object => e.EnumerateObject().Any(),
        _ => false
    };

    public static MatchSummary ParseFixture(JsonElement item)
    {
        var fixture = item.GetProperty("fixture");
        var league = item.GetProperty("league");
        var teams = item.GetProperty("teams");
        var status = fixture.GetProperty("status");
        // Canlı skor aynı cevapta gelir (ek istek yok); başlamamış maçta goals.home/away null.
        var goals = item.TryGetProperty("goals", out var g) && g.ValueKind == JsonValueKind.Object ? g : default;
        return new MatchSummary(
            fixture.GetProperty("id").GetInt32(),
            DateTimeOffset.Parse(fixture.GetProperty("date").GetString()!, CultureInfo.InvariantCulture),
            league.GetProperty("name").GetString() ?? "",
            league.GetProperty("country").GetString() ?? "",
            teams.GetProperty("home").GetProperty("name").GetString() ?? "",
            teams.GetProperty("away").GetProperty("name").GetString() ?? "",
            status.GetProperty("short").GetString() ?? "",
            OptionalInt(status, "elapsed"),
            OptionalInt(status, "extra"),
            ParseReferee(fixture),
            goals.ValueKind == JsonValueKind.Object ? OptionalInt(goals, "home") : null,
            goals.ValueKind == JsonValueKind.Object ? OptionalInt(goals, "away") : null,
            OptionalInt(teams.GetProperty("home"), "id"),
            OptionalInt(teams.GetProperty("away"), "id"));
    }

    // "Halil Umut Meler, Turkey" → "Halil Umut Meler". Atama açıklanmadıysa alan null veya boş gelir.
    public static string? ParseReferee(JsonElement fixture)
    {
        if (!fixture.TryGetProperty("referee", out var r) || r.ValueKind != JsonValueKind.String)
            return null;
        var name = r.GetString()!.Split(',', 2)[0].Trim();
        return name.Length == 0 ? null : name;
    }

    private static int? OptionalInt(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
}