using System.Globalization;
using System.Text.Json;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.Options;
using Microsoft.Extensions.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Infrastructure.FootballSource;

namespace MatchForecast.Infrastructure.ApiFootball;

// API-Football (api-sports.io v3) üzerinden fikstürleri ve maç öncesi oranları çeker; kota için sonuçlar Redis'te önbelleğe alınır.
public sealed class ApiFootballOddsProvider(
    HttpClient http,
    IRedisCacheService cache,
    IOptions<OddsProviderOptions> options,
    ILogger<ApiFootballOddsProvider> logger,
    TimeProvider? clock = null) : IOddsProvider
{
    // Saat tek yerden (DI: TimeProvider.System); testlerde doğrudan oluşturulursa sistem saati.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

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
    // Kariyer listesi hoca değişikliklerini geç işleyebilir; günde bir yenilenir (maç günü resmi 11'deki ad önceliklidir).
    private static readonly TimeSpan CoachCacheTtl = TimeSpan.FromDays(1);
    private static readonly TimeSpan LineupCacheTtl = TimeSpan.FromHours(6);
    private static readonly TimeSpan EmptyLineupCacheTtl = TimeSpan.FromMinutes(5);
    // Bitmiş maçın 11'i değişmez; API'de yoksa da sonradan nadiren eklenir.
    private static readonly TimeSpan FinishedLineupCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan EmptyFinishedLineupCacheTtl = TimeSpan.FromHours(12);
    // Maçın eksik listesi günde bir yenilenir; boşsa (henüz açıklama yok) 12 saat sonra yeniden sorulur.
    private static readonly TimeSpan InjuryCacheTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan EmptyInjuryCacheTtl = TimeSpan.FromHours(12);
    // Takımın son maçları (form, dinlenme, yedek 11): günde bir istek.
    private static readonly TimeSpan RecentMatchesCacheTtl = TimeSpan.FromHours(24);

    // Maç olayları: canlıda 60 sn (ekran dakikada bir sorar; maç başına dakikada en fazla 1 API isteği), bitmişte 12 saat.
    private static readonly TimeSpan LiveEventsCacheTtl = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FinishedEventsCacheTtl = TimeSpan.FromHours(12);
    // Biten maçın xG'si değişmez; veri yoksa (sağlayıcı o ligde xG vermiyor) daha kısa: sonradan eklenirse yakalanır.
    private static readonly TimeSpan MatchXgCacheTtl = TimeSpan.FromDays(120);
    private static readonly TimeSpan MatchXgMissingCacheTtl = TimeSpan.FromDays(7);
    // Puanlar maç bittikten birkaç dakika sonra gelebilir: boş cevap kısa süre tutulur, sonra yeniden sorulur.
    private static readonly TimeSpan EmptyRatingsCacheTtl = TimeSpan.FromMinutes(15);
    // Canlı maçın oyuncu puanları: API-Football birkaç dakikada bir günceller; tüm izleyiciler bu süre içinde aynı kaydı okur.
    private static readonly TimeSpan LiveRatingsCacheTtl = TimeSpan.FromMinutes(3);
    // Puan durumu maçlar bittikçe değişir; lig başına tek kayıt olduğu için kısa tutmak maliyetsizdir.
    private static readonly TimeSpan StandingsCacheTtl = TimeSpan.FromMinutes(15);
    // Ligin sezon maçları: hakem istatistiği günde birkaç kez güncellense yeter (lig başına 12 saatte tek istek).
    private static readonly TimeSpan SeasonFixturesCacheTtl = TimeSpan.FromHours(12);
    // Bitmiş maçın kart / penaltı sayısı değişmez.
    private static readonly TimeSpan DisciplineCacheTtl = TimeSpan.FromDays(30);
    // fixtures?ids= tek istekte en çok bu kadar maç alır.
    private const int MaxFixtureIds = 20;

    // Maç istatistikleri bu süreden sonra hâlâ yoksa sağlayıcı o maçta vermiyor sayılır.
    private static readonly TimeSpan StatsSettleTime = TimeSpan.FromDays(3);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> SeasonStatsLocks = new();

    public async Task<IReadOnlyList<MatchSummary>> GetMatchesAsync(DateOnly date, CancellationToken cancellationToken)
    {
        var key = CacheKeys.Fixtures(date);
        var cached = await cache.GetAsync<List<MatchSummary>>(key);
        if (cached is not null)
            return cached;

        var list = (await GetDayFixturesAsync(date, cancellationToken))
            .Where(m => !MatchStatus.IsFinished(m.Status))
            .Where(m => !MatchStatus.IsStaleNotStarted(m.Status, m.Kickoff, _clock.GetLocalNow()))
            .OrderBy(m => m.Kickoff)
            .ToList();

        // Süre maç maç hesaplanır (MatchCacheTtl), en kısası kullanılır: canlı ya da başlama saati gelmiş maç varsa 1 dk, yoksa en yakın başlama saatine kadar (en çok normal süre). Önceden canlı maç yoksa normal süre (30 dk) kullanılıyordu; bu sürede başlayan maçlar listede "NS" kalıyordu.
        var now = _clock.GetLocalNow();
        await cache.SetAsync(key, list, list.Count == 0 ? CacheTtl : list.Min(m => MatchCacheTtl(m, now)));

        return list;
    }

    public async Task<IReadOnlyList<MatchSummary>> GetDayFixturesAsync(DateOnly date, CancellationToken cancellationToken)
    {
        var timeZone = Uri.EscapeDataString(_opt.Timezone);
        using var doc = await GetAsync($"fixtures?date={date:yyyy-MM-dd}&timezone={timeZone}", cancellationToken);

        return doc.RootElement.GetProperty("response").EnumerateArray().Select(ParseFixture).ToList();
    }

    public async Task<IReadOnlyList<MatchSummary>> GetPopularMatchesAsync(DateOnly date, int count, CancellationToken cancellationToken)
    {
        var all = await GetMatchesAsync(date, cancellationToken);
        // Önce popüler ligler (PopularLeagues sırasıyla, ülke + lig adına göre), sonra diğerleri başlama saatine göre.
        return all
            .OrderBy(m => PopularLeagues.Rank(m) ?? int.MaxValue)
            .ThenBy(m => m.Kickoff)
            .Take(count)
            .ToList();
    }

    public async Task<MatchSummary?> GetMatchAsync(int fixtureId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.Fixture(fixtureId);
        var cached = await cache.GetAsync<MatchSummary>(key);
        if (cached is not null)
            return cached;

        var timeZone = Uri.EscapeDataString(_opt.Timezone);
        using var doc = await GetAsync($"fixtures?id={fixtureId}&timezone={timeZone}", cancellationToken);
        var items = doc.RootElement.GetProperty("response");
        if (items.GetArrayLength() == 0)
            return null;

        var match = ParseFixture(items[0]);
        await cache.SetAsync(key, match, MatchCacheTtl(match, _clock.GetLocalNow()));

        return match;
    }

    /*
     * Tek maç önbellek süresi: bitmişse normal süre (ertelenen "PST" hariç: yeni tarih / durum gecikmeden görünsün diye başlamamış maç gibi tutulur); canlıysa ya da başlama saati geçmiş ama hâlâ başlamamış görünüyorsa 1 dk (durum / skor eskimesin); başlamadıysa başlama saatine kadar (en az 1 dk, en çok normal süre). Önceden tüm durumlar normal süreyle tutuluyordu: maç öncesi alınan "NS" kopyası maç başladıktan / bittikten sonra da dönebiliyordu.
     */
    public TimeSpan MatchCacheTtl(MatchSummary match, DateTimeOffset now)
    {
        if (MatchStatus.IsFinished(match.Status) && !string.Equals(match.Status, "PST", StringComparison.OrdinalIgnoreCase))
            return CacheTtl;

        var untilKickoff = match.Kickoff - now;
        if (MatchStatus.IsLive(match.Status) || untilKickoff <= LiveCacheTtl)
            return LiveCacheTtl;

        return untilKickoff < CacheTtl ? untilKickoff : CacheTtl;
    }

    // Oran yoksa (ör. alt lig, çok uzak tarih) boş sonuç da önbelleğe alınır; aynı maç için tekrar tekrar istek yapılmaz.
    public async Task<MarketOdds?> GetMarketOddsAsync(int fixtureId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.Odds(fixtureId);
        var cached = await cache.GetAsync<MarketOdds>(key);
        if (cached is not null)
            return cached.Bookmakers == 0 ? null : cached;

        using var doc = await GetAsync($"odds?fixture={fixtureId}", cancellationToken);
        var odds = MarketOddsParser.Parse(doc.RootElement);
        await cache.SetAsync(key, odds, OddsCacheTtl);

        return odds.Bookmakers == 0 ? null : odds;
    }

    public async Task<IReadOnlyList<SquadPlayer>> GetSquadAsync(int teamId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.Squad(teamId);
        var cached = await cache.GetAsync<List<SquadPlayer>>(key);
        if (cached is not null)
            return cached;

        using var doc = await GetAsync($"players/squads?team={teamId}", cancellationToken);
        var squad = ParseSquad(doc.RootElement);
        await cache.SetAsync(key, squad, squad.Count == 0 ? EmptySquadCacheTtl : SquadCacheTtl);

        return squad;
    }

    public async Task<string?> GetCoachAsync(int teamId, CancellationToken cancellationToken) =>
        (await GetCoachRecordAsync(teamId, cancellationToken))?.Current;

    public async Task<TeamCoachRecord?> GetCoachRecordAsync(int teamId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.Coach(teamId);
        var cached = await cache.GetAsync<CachedCoach>(key);
        if (cached is not null)
            return new TeamCoachRecord(cached.Name, cached.Since, cached.Former ?? []);

        using var doc = await GetAsync($"coachs?team={teamId}", cancellationToken);
        var record = ParseCoachRecord(doc.RootElement, teamId);
        await cache.SetAsync(key, new CachedCoach(record.Current, record.CurrentSince, [.. record.Former]),
            record.Current is null ? EmptySquadCacheTtl : CoachCacheTtl);

        return record;
    }

    // Önbellekte "bulunamadı" ile "hiç sorulmadı" ayrılsın diye sarmalanır. Since / Former sonradan eklendi: eski kayıtlarda null (bilinmiyor) okunur, anahtar sürümü değişmez.
    private sealed record CachedCoach(string? Name, DateOnly? Since = null, string[]? Former = null);

    public static string? ParseCoach(JsonElement root, int teamId) => ParseCoachRecord(root, teamId).Current;

    /*
     * /coachs?team= o takımda çalışmış (eski dahil) teknik direktörleri döndürür. Şu anki: kariyerinde bu takım için bitiş tarihi (end) boş olan; birden fazlaysa başlangıcı en yeni olan. Kariyer bilgisi yoksa üst düzey "team" bu takımsa o.
     * Ayrılanlar (Former): bu takımdaki bir görevinin bitişi dolu olan ve şu an yeniden bu takımın başında olmayanlar.
     * Ad: "name" baş harfli kısaltmadır ("O. Buruk"); baş harf "firstname"in ilk kelimesiyle açılır ("Okan Buruk", CoachName).
     */
    public static TeamCoachRecord ParseCoachRecord(JsonElement root, int teamId)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return new TeamCoachRecord(null, null, []);

        static int? TeamId(JsonElement e) =>
            e.TryGetProperty("team", out var t) && t.ValueKind == JsonValueKind.Object ? OptionalInt(t, "id") : null;

        (string? Name, string Start) best = (null, "");
        var former = new List<string>();
        foreach (var c in response.EnumerateArray())
        {
            var name = CoachName(OptionalString(c, "name"), OptionalString(c, "firstname"));
            if (string.IsNullOrEmpty(name))
                continue;

            string? start = null;
            var ended = false;
            if (c.TryGetProperty("career", out var career) && career.ValueKind == JsonValueKind.Array && career.GetArrayLength() > 0)
            {
                foreach (var stint in career.EnumerateArray())
                {
                    if (TeamId(stint) != teamId)
                        continue;

                    if (!stint.TryGetProperty("end", out var end) || end.ValueKind == JsonValueKind.Null)
                        start ??= OptionalString(stint, "start") ?? "";
                    else
                        ended = true;
                }
            }
            else if (TeamId(c) == teamId)
                start = "";

            if (start is null && ended)
                former.Add(name);

            if (start is not null && (best.Name is null || string.CompareOrdinal(start, best.Start) > 0))
                best = (name, start);
        }

        var since = DateOnly.TryParse(best.Start, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : (DateOnly?)null;

        return new TeamCoachRecord(best.Name, best.Name is null ? null : since, former);
    }

    /*
     * "O. Buruk" + firstname "Okan" => "Okan Buruk". firstname / lastname birleştirilmez: resmi tam adlar çok uzun olabilir ("José Mário" + "dos Santos Mourinho Félix"); burada yalnızca kısaltılmış ilk ad açılır => "José Mourinho".
     * Baş harf firstname'in ilk harfiyle uyuşmazsa ya da name kısaltma değilse (ör. "Pep Guardiola") name olduğu gibi kalır.
     */
    public static string? CoachName(string? name, string? firstName)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name))
            return null;

        var dot = name.IndexOf(". ", StringComparison.Ordinal);
        var first = firstName?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (dot != 1 || first is null || first.Length < 2 || char.ToUpperInvariant(first[0]) != char.ToUpperInvariant(name[0]))
            return name;

        var surname = name[(dot + 2)..].Trim();

        return surname.Length == 0 ? name : $"{first} {surname}";
    }

    public Task<IReadOnlyList<TeamLineup>> GetLineupsAsync(int fixtureId, CancellationToken cancellationToken) =>
        LoadLineupsAsync(fixtureId, LineupCacheTtl, EmptyLineupCacheTtl, cancellationToken);

    /// <summary>
    /// Bitmiş maçın resmi 11'leri; değişmeyecekleri için uzun önbelleklenir (yedek muhtemel 11 için son maçlar).
    /// Önbellek anahtarı GetLineupsAsync ile aynıdır.
    /// </summary>
    /// <param name="fixtureId">Bitmiş maçın API-Football numarası.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Resmi 11'ler; API'de yoksa boş liste.</returns>
    public Task<IReadOnlyList<TeamLineup>> GetFinishedLineupsAsync(int fixtureId, CancellationToken cancellationToken) =>
        LoadLineupsAsync(fixtureId, FinishedLineupCacheTtl, EmptyFinishedLineupCacheTtl, cancellationToken);

    private async Task<IReadOnlyList<TeamLineup>> LoadLineupsAsync(int fixtureId, TimeSpan ttl, TimeSpan emptyTtl, CancellationToken cancellationToken)
    {
        var key = CacheKeys.Lineups(fixtureId);
        var cached = await cache.GetAsync<List<TeamLineup>>(key);
        if (cached is not null)
            return cached;

        using var doc = await GetAsync($"fixtures/lineups?fixture={fixtureId}", cancellationToken);
        var lineups = ParseLineups(doc.RootElement);
        await cache.SetAsync(key, lineups, lineups.Count < 2 ? emptyTtl : ttl);

        return lineups;
    }

    /// <summary>
    /// Maça özel eksik oyuncular (/injuries?fixture=); kulüplerin açıkladığı ceza ve sakatlıklar maç gününe doğru eklenir.
    /// 24 saat önbelleklenir; kayıt yoksa 12 saat sonra yeniden sorulur.
    /// </summary>
    /// <param name="fixtureId">Maçın API-Football numarası.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Eksik oyuncular; yoksa boş liste.</returns>
    public async Task<IReadOnlyList<FixtureInjury>> GetInjuriesAsync(int fixtureId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.Injuries(fixtureId);
        var cached = await cache.GetAsync<List<FixtureInjury>>(key);
        if (cached is not null)
            return cached;

        using var doc = await GetAsync($"injuries?fixture={fixtureId}", cancellationToken);
        var injuries = ParseInjuries(doc.RootElement);
        await cache.SetAsync(key, injuries, injuries.Count == 0 ? EmptyInjuryCacheTtl : InjuryCacheTtl);

        return injuries;
    }

    // response[] { player { id, name, type, reason }, team { id } }. Adı ya da takımı olmayan kayıt atlanır; aynı oyuncu bir kez.
    public static List<FixtureInjury> ParseInjuries(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return [];

        var result = new List<FixtureInjury>();
        foreach (var e in response.EnumerateArray())
        {
            if (!e.TryGetProperty("player", out var p) || p.ValueKind != JsonValueKind.Object
                || !e.TryGetProperty("team", out var t) || t.ValueKind != JsonValueKind.Object || OptionalInt(t, "id") is not { } teamId)
                continue;

            var name = OptionalString(p, "name")?.Trim();
            if (string.IsNullOrEmpty(name))
                continue;

            var id = OptionalInt(p, "id");
            if (result.Any(x => x.TeamId == teamId && (id is not null ? x.PlayerId == id : x.Player == name)))
                continue;

            result.Add(new FixtureInjury(teamId, id, name, OptionalString(p, "type")?.Trim() ?? FixtureInjury.Missing, OptionalString(p, "reason")?.Trim()));
        }

        return result;
    }

    // response[] { team { name }, coach { name }, formation, startXI[] { player { id, name, number, pos } }, substitutes[] (aynı biçim) }.
    // 11 oyuncusu olmayan (eksik/bozuk) kadro atlanır. Yedekler yoksa ya da boşsa null. Fotoğraf API'nin oyuncu görseli adresinden kurulur.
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

            var players = LineupPlayers(xi);
            if (players.Count != 11)
                continue;

            var substitutes = t.TryGetProperty("substitutes", out var bench) && bench.ValueKind == JsonValueKind.Array ? LineupPlayers(bench) : [];
            var coach = t.TryGetProperty("coach", out var c) && c.ValueKind == JsonValueKind.Object ? OptionalString(c, "name")?.Trim() : null;
            result.Add(new TeamLineup(team.Trim(), OptionalString(t, "formation")?.Trim(), players, TeamLineup.Official,
                string.IsNullOrEmpty(coach) ? null : coach, substitutes.Count > 0 ? substitutes : null));
        }

        return result;
    }

    // startXI / substitutes dizisi: [{ player { id, name, number, pos } }]; adı olmayan atlanır.
    private static List<LineupPlayer> LineupPlayers(JsonElement items) =>
        items.EnumerateArray()
            .Select(x => x.TryGetProperty("player", out var p) && p.ValueKind == JsonValueKind.Object ? p : default)
            .Where(p => p.ValueKind == JsonValueKind.Object && OptionalString(p, "name") is { Length: > 0 })
            .Select(p =>
            {
                var id = OptionalInt(p, "id");

                return new LineupPlayer(OptionalString(p, "name")!.Trim(), OptionalInt(p, "number"), LineupPosition(OptionalString(p, "pos")),
                    id, id is { } i ? FootballIds.PlayerPhoto(i) : null);
            })
            .ToList();

    private static string? LineupPosition(string? pos) => pos?.Trim().ToUpperInvariant() switch
    {
        "G" => SquadPlayer.Goalkeeper,
        "D" => SquadPlayer.Defender,
        "M" => SquadPlayer.Midfielder,
        "F" => SquadPlayer.Attacker,
        _ => null
    };

    /*
     * Takımın son 20 oynanmış maçı (fixtures?team=&last=20; iç sahadaki son 5 lig maçı kupa ve Avrupa maçları arasında da bulunsun): yalnızca bitmiş (FT / AET / PEN) resmi maçlar, en yeni önce.
     * Form maç anına göre bunlardan hesaplanır (ForecastService). Önbellek 24 saat: takım başına günde tek istek; maç bitince form en geç bu süre sonra güncellenir.
     */
    public async Task<IReadOnlyList<TeamRecentMatch>> GetRecentMatchesAsync(int teamId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.TeamRecent(teamId);
        var cached = await cache.GetAsync<List<TeamRecentMatch>>(key);
        if (cached is not null)
            return cached;

        var timeZone = Uri.EscapeDataString(_opt.Timezone);
        using var doc = await GetAsync($"fixtures?team={teamId}&last=20&timezone={timeZone}", cancellationToken);
        var matches = ParseRecentMatches(doc.RootElement, teamId);
        await cache.SetAsync(key, matches, RecentMatchesCacheTtl);

        return matches;
    }

    /*
     * İki takımın aradaki son 10 maçı (fixtures/headtohead?h2h=ev-deplasman&last=10), ev sahibinin gözünden. Önbellek 24 saat.
     */
    public async Task<IReadOnlyList<TeamRecentMatch>> GetHeadToHeadAsync(int homeTeamId, int awayTeamId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.HeadToHead(homeTeamId, awayTeamId);
        var cached = await cache.GetAsync<List<TeamRecentMatch>>(key);
        if (cached is not null)
            return cached;

        var timeZone = Uri.EscapeDataString(_opt.Timezone);
        using var doc = await GetAsync($"fixtures/headtohead?h2h={homeTeamId}-{awayTeamId}&last=10&timezone={timeZone}", cancellationToken);
        var matches = ParseRecentMatches(doc.RootElement, homeTeamId);
        await cache.SetAsync(key, matches, RecentMatchesCacheTtl);

        return matches;
    }

    /*
     * Ligin bu sezon bitmiş maçları (fixtures?league=&season=&status=FT-AET-PEN): hakem adı, takımlar ve skor. Hakem istatistiği bundan hesaplanır (RefereeRecordBuilder). Önbellek 12 saat: lig başına günde en çok iki istek.
     */
    public async Task<IReadOnlyList<RefereeFixture>> GetSeasonFixturesAsync(int leagueId, int season, CancellationToken cancellationToken)
    {
        var key = CacheKeys.SeasonFixtures(leagueId, season);
        var cached = await cache.GetAsync<List<RefereeFixture>>(key);
        if (cached is not null)
            return cached;

        var timeZone = Uri.EscapeDataString(_opt.Timezone);
        using var doc = await GetAsync($"fixtures?league={leagueId}&season={season}&status=FT-AET-PEN&timezone={timeZone}", cancellationToken);
        var fixtures = ParseSeasonFixtures(doc.RootElement);
        await cache.SetAsync(key, fixtures, SeasonFixturesCacheTtl);

        return fixtures;
    }

    /// <summary>
    /// fixtures?league=&amp;season= cevabından bitmiş maçlar (hakem adı ülke eki atılmış).
    /// </summary>
    /// <param name="root">API cevabının kökü.</param>
    /// <returns>Maçlar, en yeni önce; cevap boşsa boş liste.</returns>
    public static List<RefereeFixture> ParseSeasonFixtures(JsonElement root)
    {
        var result = new List<RefereeFixture>();
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in response.EnumerateArray())
        {
            if (!item.TryGetProperty("fixture", out var fixture) || !item.TryGetProperty("teams", out var teams)
                || !item.TryGetProperty("goals", out var goals) || OptionalInt(fixture, "id") is not { } id)
                continue;

            if (OptionalString(fixture, "date") is not { } dateText || !DateTimeOffset.TryParse(dateText, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var kickoff))
                continue;

            JsonElement Team(string side) => teams.TryGetProperty(side, out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
            var (home, away) = (Team("home"), Team("away"));
            if (home.ValueKind != JsonValueKind.Object || away.ValueKind != JsonValueKind.Object)
                continue;

            result.Add(new RefereeFixture(id, kickoff, ParseReferee(fixture), OptionalInt(home, "id"), OptionalString(home, "name") ?? "",
                OptionalInt(away, "id"), OptionalString(away, "name") ?? "", OptionalInt(goals, "home"), OptionalInt(goals, "away"),
                HalfTime(item, "home"), HalfTime(item, "away")));
        }

        return result.OrderByDescending(f => f.Kickoff).ToList();
    }

    private static int? HalfTime(JsonElement item, string side) =>
        item.TryGetProperty("score", out var score) && score.ValueKind == JsonValueKind.Object
        && score.TryGetProperty("halftime", out var half) && half.ValueKind == JsonValueKind.Object ? OptionalInt(half, side) : null;

    /*
     * Ligin bitmiş maçlarının istatistikleri: sezon tek kayıtta saklanır, yalnızca kayıtta olmayan maçlar fixtures?ids= ile 20'şerli istenir.
     * İstatistiği gelmeyen maç boş değerle saklanır (her seferinde yeniden istenmesin); yeni bitmiş maçta (StatsSettleTime) saklanmaz, sonra yeniden denenir.
     * İstek yarıda kesilirse o ana kadar alınanlar saklanır ve döner. Aynı lig için aynı anda tek yükleme yapılır.
     */
    public async Task<IReadOnlyList<FixtureStats>> GetSeasonStatsAsync(int leagueId, int season, IReadOnlyList<RefereeFixture> fixtures,
        CancellationToken cancellationToken)
    {
        var key = CacheKeys.SeasonStats(leagueId, season);
        var gate = SeasonStatsLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var stats = (await cache.GetAsync<List<FixtureStats>>(key) ?? []).ToDictionary(s => s.FixtureId);
            var missing = fixtures.Where(f => !stats.ContainsKey(f.FixtureId)).DistinctBy(f => f.FixtureId).ToList();
            if (missing.Count == 0)
                return stats.Values.ToList();

            var settled = _clock.GetUtcNow() - StatsSettleTime;
            try
            {
                foreach (var chunk in missing.Chunk(MaxFixtureIds))
                {
                    using var doc = await GetAsync($"fixtures?ids={string.Join('-', chunk.Select(f => f.FixtureId))}", cancellationToken);
                    var parsed = ParseFixtureStats(doc.RootElement).ToDictionary(s => s.FixtureId);
                    foreach (var f in chunk)
                    {
                        if (parsed.TryGetValue(f.FixtureId, out var found))
                            stats[f.FixtureId] = found;
                        else if (f.Kickoff < settled)
                            stats[f.FixtureId] = new FixtureStats(f.FixtureId);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Season statistics of league {LeagueId} ({Season}) are incomplete; continuing with {Count} matches.", leagueId, season, stats.Count);
            }

            await cache.SetAsync(key, stats.Values.ToList(), MatchXgCacheTtl);

            return stats.Values.ToList();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// fixtures?ids= cevabındaki maçların xG, korner ve sarı kart sayıları.
    /// </summary>
    /// <param name="root">API cevabının kökü.</param>
    /// <returns>İki takımının da istatistiği olan maçlar.</returns>
    public static List<FixtureStats> ParseFixtureStats(JsonElement root)
    {
        var result = new List<FixtureStats>();
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in response.EnumerateArray())
        {
            if (!item.TryGetProperty("fixture", out var fixture) || OptionalInt(fixture, "id") is not { } id
                || !item.TryGetProperty("statistics", out var statistics) || statistics.ValueKind != JsonValueKind.Array || statistics.GetArrayLength() < 2)
                continue;

            var (home, away) = (TeamStats(statistics[0]), TeamStats(statistics[1]));
            // Kart görülmeyen takımda API 0 yerine null verir; korner varsa istatistik gelmiş demektir.
            var hasStats = home.Corners is not null || away.Corners is not null;
            result.Add(new FixtureStats(id, home.ExpectedGoals, away.ExpectedGoals, hasStats ? (home.Corners ?? 0) + (away.Corners ?? 0) : null,
                hasStats ? (home.YellowCards ?? 0) + (away.YellowCards ?? 0) : null));
        }

        return result;
    }

    /*
     * Bitmiş maçların kart ve penaltı sayıları: önce maç başına önbellek (30 gün; bitmiş maç değişmez), eksikler fixtures?ids= ile 20'şerli tek istekte (cevapta maç olayları da gelir). Olayı gelmeyen maç önbelleğe yazılmaz.
     */
    public async Task<IReadOnlyList<FixtureDiscipline>> GetFixtureDisciplineAsync(IReadOnlyList<int> fixtureIds, CancellationToken cancellationToken)
    {
        var result = new List<FixtureDiscipline>();
        var missing = new List<int>();
        foreach (var id in fixtureIds.Distinct())
        {
            if (await cache.GetAsync<FixtureDiscipline>(CacheKeys.Discipline(id)) is { } cached)
                result.Add(cached);
            else
                missing.Add(id);
        }

        foreach (var chunk in missing.Chunk(MaxFixtureIds))
        {
            using var doc = await GetAsync($"fixtures?ids={string.Join('-', chunk)}", cancellationToken);
            foreach (var discipline in ParseDiscipline(doc.RootElement))
            {
                await cache.SetAsync(CacheKeys.Discipline(discipline.FixtureId), discipline, DisciplineCacheTtl);
                result.Add(discipline);
            }
        }

        return result;
    }

    /// <summary>
    /// fixtures?ids= cevabındaki her maçın olaylarından kart ve penaltı sayıları, takım tarafına göre.
    /// </summary>
    /// <remarks>
    /// Sarı: "Yellow Card"; kırmızı: "Red Card" ve "Second Yellow card"; penaltı: atılan ve kaçan ("Penalty", "Missed Penalty").
    /// Penaltı atışları (yorumda "Shootout") sayılmaz; olay listesi boş ya da yoksa maç atlanır.
    /// </remarks>
    /// <param name="root">API cevabının kökü.</param>
    /// <returns>Olayı olan maçların sayıları.</returns>
    public static List<FixtureDiscipline> ParseDiscipline(JsonElement root)
    {
        var result = new List<FixtureDiscipline>();
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in response.EnumerateArray())
        {
            if (!item.TryGetProperty("fixture", out var fixture) || OptionalInt(fixture, "id") is not { } id
                || !item.TryGetProperty("teams", out var teams) || !item.TryGetProperty("events", out var events)
                || events.ValueKind != JsonValueKind.Array || events.GetArrayLength() == 0)
                continue;

            int? TeamId(string side) => teams.TryGetProperty(side, out var t) && t.ValueKind == JsonValueKind.Object ? OptionalInt(t, "id") : null;
            var (homeId, awayId) = (TeamId("home"), TeamId("away"));
            int homeYellow = 0, awayYellow = 0, homeRed = 0, awayRed = 0, homePen = 0, awayPen = 0;
            foreach (var e in events.EnumerateArray())
            {
                if ((OptionalString(e, "comments") ?? "").Contains("Shootout", StringComparison.OrdinalIgnoreCase))
                    continue;

                var teamId = e.TryGetProperty("team", out var tm) && tm.ValueKind == JsonValueKind.Object ? OptionalInt(tm, "id") : null;
                bool home = teamId is not null && teamId == homeId, away = teamId is not null && teamId == awayId;
                if (!home && !away)
                    continue;

                var type = OptionalString(e, "type") ?? "";
                var detail = OptionalString(e, "detail") ?? "";
                if (type.Equals("Card", StringComparison.OrdinalIgnoreCase))
                {
                    var red = detail.Contains("Red", StringComparison.OrdinalIgnoreCase) || detail.Contains("Second", StringComparison.OrdinalIgnoreCase);
                    if (red && home)
                        homeRed++;
                    else if (red)
                        awayRed++;
                    else if (home)
                        homeYellow++;
                    else
                        awayYellow++;
                }
                else if (type.Equals("Goal", StringComparison.OrdinalIgnoreCase) && detail.Contains("Penalty", StringComparison.OrdinalIgnoreCase))
                {
                    if (home)
                        homePen++;
                    else
                        awayPen++;
                }
            }

            result.Add(new FixtureDiscipline(id, homeYellow, awayYellow, homeRed, awayRed, homePen, awayPen));
        }

        return result;
    }

    /*
     * Takımın oynanacak sonraki 3 maçı (fixtures?team=&next=3): hazırlık maçları ve ertelenmiş / iptal maçlar hariç, en yakın önce.
     * Maçın önceliği için (birkaç gün sonra daha önemli maçı olan takım rotasyon yapabilir). Önbellek normal süre (OddsProvider:CacheMinutes): takım başına bu sürede tek istek.
     */
    public async Task<IReadOnlyList<TeamNextMatch>> GetNextMatchesAsync(int teamId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.TeamNext(teamId);
        var cached = await cache.GetAsync<List<TeamNextMatch>>(key);
        if (cached is not null)
            return cached;

        var timeZone = Uri.EscapeDataString(_opt.Timezone);
        using var doc = await GetAsync($"fixtures?team={teamId}&next=3&timezone={timeZone}", cancellationToken);
        var matches = ParseNextMatches(doc.RootElement, teamId);
        await cache.SetAsync(key, matches, CacheTtl);

        return matches;
    }

    /// <summary>
    /// fixtures?team=&amp;next= cevabından takımın sonraki maçları, takımın gözünden (rakip, iç saha mı), en yakın önce.
    /// </summary>
    /// <remarks>
    /// Hazırlık maçları (lig adında "Friendlies") ile ertelenmiş, iptal ya da hükmen (PST / CANC / ABD / AWD / WO) maçlar atılır.
    /// </remarks>
    /// <param name="root">API cevabının kökü.</param>
    /// <param name="teamId">Takımın API-Football numarası.</param>
    /// <returns>Sonraki maçlar; cevap boşsa boş liste.</returns>
    public static List<TeamNextMatch> ParseNextMatches(JsonElement root, int teamId)
    {
        var result = new List<TeamNextMatch>();
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in response.EnumerateArray())
        {
            if (!item.TryGetProperty("fixture", out var fixture) || !item.TryGetProperty("teams", out var teams))
                continue;

            var status = fixture.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Object ? OptionalString(st, "short") : null;
            if (status is "PST" or "CANC" or "ABD" or "AWD" or "WO")
                continue;

            var league = item.TryGetProperty("league", out var l) && l.ValueKind == JsonValueKind.Object ? OptionalString(l, "name")?.Trim() ?? "" : "";
            if (league.Contains("Friendlies", StringComparison.OrdinalIgnoreCase))
                continue;

            if (OptionalString(fixture, "date") is not { } dateText || !DateTimeOffset.TryParse(dateText, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var kickoff))
                continue;

            int? Id(string side) => teams.TryGetProperty(side, out var t) && t.ValueKind == JsonValueKind.Object ? OptionalInt(t, "id") : null;
            var side = Id("home") == teamId ? "home" : Id("away") == teamId ? "away" : null;
            if (side is null)
                continue;

            var other = side == "home" ? "away" : "home";
            var opponent = teams.TryGetProperty(other, out var o) && o.ValueKind == JsonValueKind.Object ? OptionalString(o, "name") : null;
            result.Add(new TeamNextMatch(kickoff, league, OptionalInt(fixture, "id") ?? 0, opponent, side == "home"));
        }

        return result.OrderBy(m => m.Kickoff).ToList();
    }

    /*
     * Sonuç takımın gözünden: önce teams.{taraf}.winner (true / false; uzatma ve penaltıda kazananı da verir), yoksa golleri karşılaştırılır. Hazırlık maçları (lig adında "Friendlies") ve bitmemiş / hükmen / iptal maçlar atılır.
     */
    public static List<TeamRecentMatch> ParseRecentMatches(JsonElement root, int teamId)
    {
        var result = new List<TeamRecentMatch>();
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in response.EnumerateArray())
        {
            if (!item.TryGetProperty("fixture", out var fixture) || !item.TryGetProperty("teams", out var teams)
                || !item.TryGetProperty("goals", out var goals))
                continue;

            var status = fixture.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.Object ? OptionalString(st, "short") : null;
            if (status is not ("FT" or "AET" or "PEN"))
                continue;

            var league = item.TryGetProperty("league", out var l) && l.ValueKind == JsonValueKind.Object ? OptionalString(l, "name")?.Trim() ?? "" : "";
            if (league.Contains("Friendlies", StringComparison.OrdinalIgnoreCase))
                continue;

            if (OptionalString(fixture, "date") is not { } dateText || !DateTimeOffset.TryParse(dateText, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var kickoff))
                continue;

            int? Id(string side) => teams.TryGetProperty(side, out var t) && t.ValueKind == JsonValueKind.Object ? OptionalInt(t, "id") : null;
            var side = Id("home") == teamId ? "home" : Id("away") == teamId ? "away" : null;
            if (side is null)
                continue;

            var other = side == "home" ? "away" : "home";

            var winner = teams.GetProperty(side).TryGetProperty("winner", out var w) && w.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? w.GetBoolean() : (bool?)null;
            var (own, opp) = (OptionalInt(goals, side), OptionalInt(goals, other));
            var res = winner switch
            {
                true => "W",
                false => "L",
                _ when own is { } a && opp is { } b => a > b ? "W" : a < b ? "L" : "D",
                _ => null
            };
            var opponent = teams.TryGetProperty(other, out var o) && o.ValueKind == JsonValueKind.Object ? OptionalString(o, "name") : null;
            if (res is not null)
                result.Add(new TeamRecentMatch(kickoff, league, res, OptionalInt(fixture, "id") ?? 0, opponent, side == "home", own, opp,
                    VenueText(fixture, "city"), IsLeague: IsLeagueRound(OptionalString(l, "round")), LeagueId: OptionalInt(l, "id"),
                    Season: OptionalInt(l, "season"), VenueName: VenueText(fixture, "name")));
        }

        return result.OrderByDescending(m => m.Kickoff).ToList();
    }

    /// <summary>
    /// Tur adı ulusal lig haftası mı ("Regular Season - 15", "Apertura - 5", "Championship Round - 3") ?
    /// Kupa turları, grup maçları, Avrupa lig aşaması ("League Stage - 6") ve Uluslar Ligi ("League A - 3") lig sayılmaz.
    /// </summary>
    /// <param name="round">API-Football league.round.</param>
    /// <returns>Lig haftasıysa true, değilse false; tur bilinmiyorsa null.</returns>
    public static bool? IsLeagueRound(string? round)
    {
        if (string.IsNullOrWhiteSpace(round))
            return null;

        var dash = round.LastIndexOf(" - ", StringComparison.Ordinal);

        return dash > 0 && int.TryParse(round[(dash + 3)..], out _)
            && !round.StartsWith("League ", StringComparison.OrdinalIgnoreCase)
            && !round.Contains("Group", StringComparison.OrdinalIgnoreCase)
            && !round.Contains("Qualif", StringComparison.OrdinalIgnoreCase);
    }

    /*
     * Takım istatistikleri (fixtures/statistics). Devre arasında istenince değerler ilk yarınınkidir; ayrıca "half" parametresine gerek yoktur. Önbellek olaylarla aynı: canlıda 60 sn, bitmişte 12 saat.
     */
    public async Task<MatchStatistics?> GetStatisticsAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        var finished = MatchStatus.IsFinished(match.Status);
        if (!finished && !MatchStatus.IsLive(match.Status))
            return null;

        var key = CacheKeys.Statistics(match.Id);
        var cached = await cache.GetAsync<MatchStatistics>(key);
        if (cached is not null)
            return cached;

        using var doc = await GetAsync($"fixtures/statistics?fixture={match.Id}", cancellationToken);
        var stats = ParseStatistics(doc.RootElement, match);
        if (stats is not null)
            await cache.SetAsync(key, stats, finished ? FinishedEventsCacheTtl : LiveEventsCacheTtl);

        return stats;
    }

    /*
     * Biten maçın xG'si (fixtures/statistics, tek istek iki takım). Önbellek maç numarasına göre: xG var => 120 gün, yok => 7 gün (aynı lig için tekrar tekrar istek atılmasın).
     * Takım numarası olmayan ya da iki takımı vermeyen cevap null döner ve önbelleğe yazılmaz.
     */
    public async Task<MatchXg?> GetMatchXgAsync(int fixtureId, CancellationToken cancellationToken)
    {
        var key = CacheKeys.MatchXg(fixtureId);
        var cached = await cache.GetAsync<MatchXg>(key);
        if (cached is not null)
            return cached;

        using var doc = await GetAsync($"fixtures/statistics?fixture={fixtureId}", cancellationToken);
        var xg = ParseMatchXg(doc.RootElement);
        if (xg is not null)
            await cache.SetAsync(key, xg, xg.HomeXg is null || xg.AwayXg is null ? MatchXgMissingCacheTtl : MatchXgCacheTtl);

        return xg;
    }

    /// <summary>
    /// fixtures/statistics cevabından iki takımın xG'si; iki takımın numarası okunamazsa null. xG alanı yoksa takımın değeri null.
    /// </summary>
    /// <param name="root">API cevabının kökü.</param>
    /// <returns>İlk takım ev sahibi sayılır (API sırası); xG yoksa değerler null.</returns>
    public static MatchXg? ParseMatchXg(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array || response.GetArrayLength() < 2)
            return null;

        var teams = response.EnumerateArray().Take(2).ToList();
        int? Id(JsonElement t) => t.TryGetProperty("team", out var team) && team.ValueKind == JsonValueKind.Object ? OptionalInt(team, "id") : null;
        if (Id(teams[0]) is not { } first || Id(teams[1]) is not { } second)
            return null;

        var (home, away) = (TeamStats(teams[0]), TeamStats(teams[1]));

        return new MatchXg(first, home.ExpectedGoals, second, away.ExpectedGoals, home.Corners, away.Corners);
    }

    /*
     * response: [{ team: { id }, statistics: [{ type, value }] }, ...]. Takım, numarası biliniyorsa ona göre; bilinmiyorsa sıraya göre (ilk ev sahibi) eşlenir. Değerler sayı ya da "55%" / "1.21" metni olabilir; null değer null kalır.
     * İki takımın verisi yoksa null.
     */
    public static MatchStatistics? ParseStatistics(JsonElement root, MatchSummary match)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array || response.GetArrayLength() < 2)
            return null;

        var teams = response.EnumerateArray().ToList();
        int? TeamId(JsonElement t) => t.TryGetProperty("team", out var team) && team.ValueKind == JsonValueKind.Object ? OptionalInt(team, "id") : null;
        var home = match.HomeTeamId is { } h ? teams.FirstOrDefault(t => TeamId(t) == h) : default;
        var away = match.AwayTeamId is { } a ? teams.FirstOrDefault(t => TeamId(t) == a) : default;
        if (home.ValueKind != JsonValueKind.Object || away.ValueKind != JsonValueKind.Object)
            (home, away) = (teams[0], teams[1]);

        return new MatchStatistics(TeamStats(home), TeamStats(away));
    }

    private static TeamMatchStats TeamStats(JsonElement team)
    {
        var values = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
        if (team.TryGetProperty("statistics", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var s in list.EnumerateArray())
                if (s.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String)
                    values[type.GetString()!] = s.TryGetProperty("value", out var v) ? StatNumber(v) : null;

        int? Int(string name) => values.TryGetValue(name, out var v) && v is { } d ? (int)Math.Round(d) : null;
        double? Dbl(string name) => values.TryGetValue(name, out var v) ? v : null;

        return new TeamMatchStats(Int("Total Shots"), Int("Shots on Goal"), Int("Ball Possession"), Int("Corner Kicks"),
            Int("Yellow Cards"), Int("Red Cards"), Int("Fouls"), Dbl("expected_goals"));
    }

    private static double? StatNumber(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number => v.GetDouble(),
        JsonValueKind.String when double.TryParse(v.GetString()!.TrimEnd('%').Trim(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
        _ => null
    };

    /*
     * Bitmiş maçta oyuncu puanları (fixtures/players). Sıra ve diziliş resmi ilk 11'den (lineups, ayrı önbellekli) gelir; kadro alınamazsa mevkiye göre sıralanır. Bitmiş maçın verisi değişmediği için olaylar gibi 12 saat; puan henüz yoksa 15 dk önbellekte tutulur. Maç bitmediyse istek yapılmaz.
     */
    public async Task<MatchPlayerRatings?> GetPlayerRatingsAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        var live = MatchStatus.IsLive(match.Status);
        if (!live && !MatchStatus.IsFinished(match.Status))
            return null;

        var key = CacheKeys.PlayerRatings(match.Id);
        var cached = await cache.GetAsync<CachedRatings>(key);
        if (cached is not null)
            return cached.Ratings;

        using var doc = await GetAsync($"fixtures/players?fixture={match.Id}", cancellationToken);
        IReadOnlyList<TeamLineup> lineups = [];
        try { lineups = await GetLineupsAsync(match.Id, cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Lineups for fixture {FixtureId} could not be loaded; ratings are ordered by position.", match.Id);
        }
        var ratings = ParsePlayerRatings(doc.RootElement, match, lineups);
        if (ratings is not null && match.Season is { } season)
            ratings = await WithFullNamesAsync(ratings, match, season, cancellationToken);

        if (ratings is not null)
        {
            try { ratings = ApplyEvents(ratings, await GetEventsAsync(match, cancellationToken)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Events for fixture {FixtureId} could not be loaded; substitution marks are skipped.", match.Id);
            }
        }

        // Canlı maçta puanlar değişir: kısa önbellek (maç bitince en geç bu süre sonra bitmiş maç puanları uzun önbelleklenir).
        await cache.SetAsync(key, new CachedRatings(ratings), live ? LiveRatingsCacheTtl : ratings is null ? EmptyRatingsCacheTtl : FinishedEventsCacheTtl);

        return ratings;
    }

    /*
     * Maç olaylarından oyuncu değişikliği ve atılma işaretleri: değişiklikte RelatedId çıkan (SubbedOff = dakika), PlayerId giren (SubbedOn); kırmızı kart / ikinci sarıda SentOff. Oyuncular numarayla eşlenir; numarasız olay atlanır.
     */
    public static MatchPlayerRatings ApplyEvents(MatchPlayerRatings ratings, IReadOnlyList<MatchEvent> events)
    {
        var off = new Dictionary<int, int>();
        var on = new Dictionary<int, int>();
        var sentOff = new HashSet<int>();
        foreach (var e in events)
        {
            if (e.Type == MatchEventTypes.Substitution)
            {
                if (e.RelatedId is { } outId)
                    off.TryAdd(outId, e.Minute);

                if (e.PlayerId is { } inId)
                    on.TryAdd(inId, e.Minute);
            }
            else if (e.Type is MatchEventTypes.RedCard or MatchEventTypes.SecondYellow && e.PlayerId is { } redId)
                sentOff.Add(redId);
        }
        if (off.Count == 0 && on.Count == 0 && sentOff.Count == 0)
            return ratings;

        IReadOnlyList<PlayerRating> Mark(IReadOnlyList<PlayerRating> players) => players
            .Select(p => p.PlayerId is not { } id ? p : p with
            {
                SubbedOff = off.TryGetValue(id, out var o) ? o : p.SubbedOff,
                SubbedOn = on.TryGetValue(id, out var n) ? n : p.SubbedOn,
                SentOff = p.SentOff || sentOff.Contains(id)
            })
            .ToList();

        return ratings with { Home = Mark(ratings.Home), Away = Mark(ratings.Away) };
    }

    // Kısaltılmış adlar ("J. Oblak") takım kadrosunun ilk adıyla açılır ("Jan Oblak"); alınamazsa kısaltma kalır.
    private async Task<MatchPlayerRatings> WithFullNamesAsync(MatchPlayerRatings ratings, MatchSummary match, int season, CancellationToken cancellationToken)
    {
        async Task<IReadOnlyList<PlayerRating>> Expand(IReadOnlyList<PlayerRating> players, int? teamId)
        {
            if (teamId is not { } id || !players.Any(p => p.PlayerId is not null))
                return players;

            try
            {
                var names = await GetPlayerNamesAsync(id, season, cancellationToken);

                return players.Select(p => p.PlayerId is { } pid && names.TryGetValue(pid, out var full) ? p with { Name = full } : p).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Player names for team {TeamId} could not be loaded; abbreviated names are kept.", id);

                return players;
            }
        }

        return ratings with { Home = await Expand(ratings.Home, match.HomeTeamId), Away = await Expand(ratings.Away, match.AwayTeamId) };
    }

    /*
     * Takımın sezon oyuncularının açılmış adları (players?team=&season=, sayfalı; en çok PlayerNamePages sayfa).
     * "J. Oblak" + firstname "Jan" => "Jan Oblak" (CoachName ile aynı kural; kısaltma değilse ad olduğu gibi). Kadro hafta içinde pek değişmediği için 7 gün önbellek; boşsa 1 gün.
     */
    public async Task<IReadOnlyDictionary<int, string>> GetPlayerNamesAsync(int teamId, int season, CancellationToken cancellationToken)
    {
        var key = CacheKeys.PlayerNames(teamId, season);
        var cached = await cache.GetAsync<Dictionary<int, string>>(key);
        if (cached is not null)
            return cached;

        var names = new Dictionary<int, string>();
        for (var page = 1; page <= PlayerNamePages; page++)
        {
            using var doc = await GetAsync($"players?team={teamId}&season={season}&page={page}", cancellationToken);
            foreach (var (id, name) in ParsePlayerNames(doc.RootElement))
                names.TryAdd(id, name);
            var total = doc.RootElement.TryGetProperty("paging", out var paging) && paging.ValueKind == JsonValueKind.Object
                ? OptionalInt(paging, "total") ?? 1 : 1;
            if (page >= total)
                break;
        }
        await cache.SetAsync(key, names, names.Count == 0 ? TimeSpan.FromDays(1) : SquadCacheTtl);

        return names;
    }

    private const int PlayerNamePages = 4;

    /*
     * Takımın oyuncularının bu sezonki istatistiği (players?team=&season=, sayfalı; en çok PlayerNamePages sayfa). İstatistik her maçtan sonra değiştiği için 12 saat önbellek; boşsa 1 gün. Takım başına günde en çok iki kez 4 istek.
     */
    public async Task<IReadOnlyList<PlayerSeasonStats>> GetPlayerSeasonStatsAsync(int teamId, int season, CancellationToken cancellationToken)
    {
        var key = CacheKeys.PlayerSeasonStats(teamId, season);
        var cached = await cache.GetAsync<List<PlayerSeasonStats>>(key);
        if (cached is not null)
            return cached;

        var stats = new List<PlayerSeasonStats>();
        for (var page = 1; page <= PlayerNamePages; page++)
        {
            using var doc = await GetAsync($"players?team={teamId}&season={season}&page={page}", cancellationToken);
            stats.AddRange(ParsePlayerSeasonStats(doc.RootElement, teamId));
            var total = doc.RootElement.TryGetProperty("paging", out var paging) && paging.ValueKind == JsonValueKind.Object
                ? OptionalInt(paging, "total") ?? 1 : 1;
            if (page >= total)
                break;
        }
        await cache.SetAsync(key, stats, stats.Count == 0 ? TimeSpan.FromDays(1) : TimeSpan.FromHours(12));

        return stats;
    }

    /*
     * response[] { player { id, name, firstname }, statistics[] { team { id }, games { appearences, lineups, minutes, rating }, goals { total, assists }, tackles { total, interceptions }, dribbles { success } } }. Kısaltılmış ad firstname ile açılır ("G. Orban" => "Gyula Orban", CoachName).
     * Yalnızca bu takımın satırları toplanır (oyuncu sezon içinde takım değiştirdiyse eski takımınınkiler sayılmaz). Puan, maç sayısına göre ağırlıklı ortalamadır. Hiç maçı olmayan oyuncu atlanır.
     */
    public static IEnumerable<PlayerSeasonStats> ParsePlayerSeasonStats(JsonElement root, int teamId)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var item in response.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("player", out var p) || p.ValueKind != JsonValueKind.Object
                || OptionalInt(p, "id") is not { } id || OptionalString(p, "name") is not { Length: > 0 } name
                || !item.TryGetProperty("statistics", out var statistics) || statistics.ValueKind != JsonValueKind.Array)
                continue;

            int apps = 0, starts = 0, minutes = 0, goals = 0, assists = 0, tackles = 0, interceptions = 0, dribbles = 0, missedPenalties = 0;
            int? penalties = null;
            double ratingSum = 0;
            var rated = 0;
            foreach (var s in statistics.EnumerateArray())
            {
                if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("team", out var t) || t.ValueKind != JsonValueKind.Object
                    || OptionalInt(t, "id") != teamId)
                    continue;

                var games = s.TryGetProperty("games", out var g) && g.ValueKind == JsonValueKind.Object ? g : default;
                var goalStats = s.TryGetProperty("goals", out var gl) && gl.ValueKind == JsonValueKind.Object ? gl : default;
                var played = games.ValueKind == JsonValueKind.Object ? OptionalInt(games, "appearences") ?? 0 : 0;
                apps += played;
                if (games.ValueKind == JsonValueKind.Object)
                {
                    starts += OptionalInt(games, "lineups") ?? 0;
                    minutes += OptionalInt(games, "minutes") ?? 0;
                    if (played > 0 && OptionalString(games, "rating") is { } r
                        && double.TryParse(r, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rating))
                    {
                        ratingSum += rating * played;
                        rated += played;
                    }
                }

                if (goalStats.ValueKind == JsonValueKind.Object)
                {
                    goals += OptionalInt(goalStats, "total") ?? 0;
                    assists += OptionalInt(goalStats, "assists") ?? 0;
                }

                if (s.TryGetProperty("tackles", out var tk) && tk.ValueKind == JsonValueKind.Object)
                {
                    tackles += OptionalInt(tk, "total") ?? 0;
                    interceptions += OptionalInt(tk, "interceptions") ?? 0;
                }

                if (s.TryGetProperty("dribbles", out var dr) && dr.ValueKind == JsonValueKind.Object)
                    dribbles += OptionalInt(dr, "success") ?? 0;

                if (s.TryGetProperty("penalty", out var pn) && pn.ValueKind == JsonValueKind.Object)
                {
                    penalties = OptionalInt(pn, "scored") is { } scored ? (penalties ?? 0) + scored : penalties;
                    missedPenalties += OptionalInt(pn, "missed") ?? 0;
                }
            }
            if (apps > 0)
                yield return new PlayerSeasonStats(id, CoachName(name, OptionalString(p, "firstname")) ?? name.Trim(), apps, starts, minutes, goals, assists,
                    rated > 0 ? Math.Round(ratingSum / rated, 2) : null, tackles, interceptions, dribbles, penalties, missedPenalties);
        }
    }

    // response[] { player { id, name, firstname } } => (id, açılmış ad)
    public static IEnumerable<(int Id, string Name)> ParsePlayerNames(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var item in response.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("player", out var p) || p.ValueKind != JsonValueKind.Object)
                continue;

            if (OptionalInt(p, "id") is { } id && CoachName(OptionalString(p, "name"), OptionalString(p, "firstname")) is { } name)
                yield return (id, name);
        }
    }

    private sealed record CachedRatings(MatchPlayerRatings? Ratings);

    /*
     * response: [{ team: { id }, players: [{ player: { id, name, photo }, statistics: [{ games: { minutes, number, position, rating: "7.3", captain, substitute }, goals: { total, assists } }] }] }]. Takım eşlemesi ParseStatistics ile aynı (numara, yoksa sıra). Puanı olmayan (oynamayan) oyuncu atlanır; iki takımda da puan yoksa null.
     * Sıra: ilk 11 resmi kadrodaki sırayla (kaleciden hücuma; diziliş de verilir), kadro eksikse mevkiye göre (kaleci, defans, orta saha, forvet; diziliş verilmez); ardından oyuna girenler giriş sırasıyla (en çok oynayan önce).
     */
    public static MatchPlayerRatings? ParsePlayerRatings(JsonElement root, MatchSummary match, IReadOnlyList<TeamLineup>? lineups = null)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array || response.GetArrayLength() < 2)
            return null;

        var teams = response.EnumerateArray().ToList();
        int? TeamId(JsonElement t) => t.TryGetProperty("team", out var team) && team.ValueKind == JsonValueKind.Object ? OptionalInt(team, "id") : null;
        var home = match.HomeTeamId is { } h ? teams.FirstOrDefault(t => TeamId(t) == h) : default;
        var away = match.AwayTeamId is { } a ? teams.FirstOrDefault(t => TeamId(t) == a) : default;
        if (home.ValueKind != JsonValueKind.Object || away.ValueKind != JsonValueKind.Object)
            (home, away) = (teams[0], teams[1]);

        var (homePlayers, homeFormation) = Ordered(TeamRatings(home), lineups?.FirstOrDefault(l => l.Team == match.HomeTeam));
        var (awayPlayers, awayFormation) = Ordered(TeamRatings(away), lineups?.FirstOrDefault(l => l.Team == match.AwayTeam));

        return homePlayers.Count == 0 && awayPlayers.Count == 0
            ? null
            : new MatchPlayerRatings(homePlayers, awayPlayers, homeFormation, awayFormation);
    }

    private static (List<PlayerRating> Players, string? Formation) Ordered(List<PlayerRating> players, TeamLineup? lineup)
    {
        var order = new Dictionary<int, int>();
        if (lineup is not null)
            for (var i = 0; i < lineup.Players.Count; i++)
                if (lineup.Players[i].PlayerId is { } id)
                    order.TryAdd(id, i);

        /*
         * İlk 11 resmi kadrodan belirlenir: API'nin games.substitute alanı bazı maçlarda oyuna girenler için de false gelir (yedekler ilk 11'e karışır, saha çizilemez). Kadro varsa kadrodakiler ilk 11, diğerleri oyuna girenler (Substitute buna göre düzeltilir); kadro yoksa substitute alanına göre, mevki sırasıyla.
         */
        var fromLineup = order.Count > 0 && players.Any(p => p.PlayerId is { } id && order.ContainsKey(id));
        bool IsStarter(PlayerRating p) => fromLineup ? p.PlayerId is { } id && order.ContainsKey(id) : !p.Substitute;
        var starters = players.Where(IsStarter).Select(p => p with { Substitute = false });
        starters = fromLineup ? starters.OrderBy(p => order[p.PlayerId!.Value]) : starters.OrderBy(p => PositionRank(p.Position));
        var subs = players.Where(p => !IsStarter(p)).Select(p => p with { Substitute = true })
            .OrderByDescending(p => p.Minutes ?? 0).ThenBy(p => PositionRank(p.Position));

        return (starters.Concat(subs).ToList(), fromLineup ? lineup!.Formation : null);
    }

    private static int PositionRank(string? position) => position switch
    {
        "Goalkeeper" => 0,
        "Defender" => 1,
        "Midfielder" => 2,
        "Attacker" => 3,
        _ => 4
    };

    private static List<PlayerRating> TeamRatings(JsonElement team)
    {
        var list = new List<PlayerRating>();
        if (!team.TryGetProperty("players", out var players) || players.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var p in players.EnumerateArray())
        {
            var player = p.TryGetProperty("player", out var pl) && pl.ValueKind == JsonValueKind.Object ? pl : default;
            var stats = p.TryGetProperty("statistics", out var st) && st.ValueKind == JsonValueKind.Array && st.GetArrayLength() > 0 ? st[0] : default;
            if (player.ValueKind != JsonValueKind.Object || stats.ValueKind != JsonValueKind.Object)
                continue;

            var games = stats.TryGetProperty("games", out var g) && g.ValueKind == JsonValueKind.Object ? g : default;
            var goals = stats.TryGetProperty("goals", out var gl) && gl.ValueKind == JsonValueKind.Object ? gl : default;
            var name = OptionalString(player, "name");
            // Puanı olmayan ama oynamış oyuncu (ör. erken çıkan ilk 11 oyuncusu) puansız tutulur: saha 11 kişiyle çizilsin.
            // Hiç oynamayan (dakika yok) atlanır.
            var rating = games.ValueKind == JsonValueKind.Object && games.TryGetProperty("rating", out var r) ? StatNumber(r) : null;
            if (rating is <= 0)
                rating = null;

            if (string.IsNullOrWhiteSpace(name) || games.ValueKind != JsonValueKind.Object || rating is null && OptionalInt(games, "minutes") is not > 0)
                continue;

            bool Flag(string field) => games.TryGetProperty(field, out var f) && f.ValueKind == JsonValueKind.True;
            list.Add(new PlayerRating(OptionalInt(player, "id"), name, OptionalString(player, "photo"), RatingPosition(OptionalString(games, "position")),
                OptionalInt(games, "number"), OptionalInt(games, "minutes"), rating is { } value ? Math.Round(value, 1) : null, Flag("substitute"), Flag("captain"),
                goals.ValueKind == JsonValueKind.Object ? OptionalInt(goals, "total") ?? 0 : 0,
                goals.ValueKind == JsonValueKind.Object ? OptionalInt(goals, "assists") ?? 0 : 0));
        }

        return list;
    }

    /*
     * Puan durumu (standings?league=&season=). Lig ve sezon başına bir kez alınır, aynı ligin bütün maçları paylaşır;
     * 15 dk önbellek (lig usulü olmayan turnuvada boş cevap da tutulur). Maçın takımlarını içeren grup döner.
     */
    public async Task<LeagueStandings?> GetStandingsAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        // Lig / sezon bilgisi eklenmeden önce önbelleğe yazılmış maç: kayıt silinip fikstür yeniden alınır.
        if (match.LeagueId is null || match.Season is null)
        {
            await cache.RemoveAsync(CacheKeys.Fixture(match.Id));
            match = await GetMatchAsync(match.Id, cancellationToken) ?? match;
        }

        if (match.LeagueId is not { } league || match.Season is not { } season)
            return null;

        var key = CacheKeys.Standings(league, season);
        var cached = await cache.GetAsync<CachedStandings>(key);
        if (cached is null)
        {
            using var doc = await GetAsync($"standings?league={league}&season={season}", cancellationToken);
            cached = ParseStandingGroups(doc.RootElement);
            await cache.SetAsync(key, cached, StandingsCacheTtl);
        }

        return PickGroup(cached, match);
    }

    public sealed record StandingGroup(string? Name, List<StandingRow> Rows);
    public sealed record CachedStandings(string League, List<StandingGroup> Groups);

    /*
     * response: [{ league: { name, standings: [[{ rank, team: { id, name, logo }, points, goalsDiff, group, form, description, all / home / away: { played, win, draw, lose, goals: { for, against } } }]] } }]. Her iç dizi bir gruptur.
     */
    public static CachedStandings ParseStandingGroups(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array || response.GetArrayLength() == 0
            || !response[0].TryGetProperty("league", out var league) || league.ValueKind != JsonValueKind.Object)

            return new CachedStandings("", []);

        var groups = new List<StandingGroup>();
        if (league.TryGetProperty("standings", out var standings) && standings.ValueKind == JsonValueKind.Array)
            foreach (var group in standings.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.Array))
            {
                var rows = group.EnumerateArray().Select(StandingRowOf).OfType<StandingRow>().OrderBy(r => r.Rank).ToList();
                if (rows.Count > 0)
                    groups.Add(new StandingGroup(group.EnumerateArray().Select(e => OptionalString(e, "group")).FirstOrDefault(x => x is not null), rows));
            }

        return new CachedStandings(OptionalString(league, "name") ?? "", groups);
    }

    private static StandingRow? StandingRowOf(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || OptionalInt(e, "rank") is not { } rank
            || !e.TryGetProperty("team", out var team) || team.ValueKind != JsonValueKind.Object || OptionalString(team, "name") is not { } name)

            return null;

        var all = e.TryGetProperty("all", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
        var goals = all.ValueKind == JsonValueKind.Object && all.TryGetProperty("goals", out var g) && g.ValueKind == JsonValueKind.Object ? g : default;
        int Num(JsonElement parent, string field) => parent.ValueKind == JsonValueKind.Object ? OptionalInt(parent, field) ?? 0 : 0;
        VenueRecord? Venue(string field)
        {
            if (!e.TryGetProperty(field, out var v) || v.ValueKind != JsonValueKind.Object || OptionalInt(v, "played") is not { } played)
                return null;

            var vg = v.TryGetProperty("goals", out var x) && x.ValueKind == JsonValueKind.Object ? x : default;

            return new VenueRecord(played, Num(vg, "for"), Num(vg, "against"));
        }

        return new StandingRow(rank, OptionalInt(team, "id"), name, OptionalString(team, "logo"),
            Num(all, "played"), Num(all, "win"), Num(all, "draw"), Num(all, "lose"), Num(goals, "for"), Num(goals, "against"),
            OptionalInt(e, "goalsDiff") ?? 0, OptionalInt(e, "points") ?? 0,
            string.IsNullOrWhiteSpace(OptionalString(e, "form")) ? null : OptionalString(e, "form"),
            string.IsNullOrWhiteSpace(OptionalString(e, "description")) ? null : OptionalString(e, "description"),
            Home: Venue("home"), Away: Venue("away"));
    }

    /*
     * Canlı puan durumu: ligin oynanmakta olan maçlarının anlık skoru tabloya işlenir (API'nin tablosu maç bitince güncellenir). Her takıma bir maç, attığı / yediği gol ve skora göre G/B/M ile puan eklenir; tablo puan, averaj, atılan gol ve eski sıraya göre yeniden dizilir. Bölge açıklaması sıraya aittir (yeni sıranın açıklaması alınır). Skoru bilinmeyen ya da takımı tabloda olmayan maç atlanır; işlenecek maç yoksa tablo olduğu gibi döner.
     */
    public static LeagueStandings ApplyLive(LeagueStandings standings, IEnumerable<MatchSummary> leagueMatches)
    {
        var rows = standings.Rows.ToList();
        int Index(int? id, string name) => rows.FindIndex(r => r.TeamId is not null && r.TeamId == id || r.Team == name);
        var applied = false;
        foreach (var m in leagueMatches.Where(m => MatchStatus.IsLive(m.Status)).DistinctBy(m => m.Id))
        {
            if (m.HomeGoals is not { } hg || m.AwayGoals is not { } ag)
                continue;

            int home = Index(m.HomeTeamId, m.HomeTeam), away = Index(m.AwayTeamId, m.AwayTeam);
            if (home < 0 || away < 0 || home == away)
                continue;

            rows[home] = WithResult(rows[home], hg, ag, m.AwayTeam, m.Elapsed);
            rows[away] = WithResult(rows[away], ag, hg, m.HomeTeam, m.Elapsed);
            applied = true;
        }
        if (!applied)
            return standings;

        var zones = standings.Rows.GroupBy(r => r.Rank).ToDictionary(g => g.Key, g => g.First().Description);
        var ordered = rows
            .OrderByDescending(r => r.Points).ThenByDescending(r => r.GoalsDiff).ThenByDescending(r => r.GoalsFor).ThenBy(r => r.Rank)
            .Select((r, i) => r with { Rank = i + 1, Description = zones.GetValueOrDefault(i + 1), RankChange = r.Rank - (i + 1) })
            .ToList();

        return standings with { Rows = ordered, Live = true };
    }

    private static StandingRow WithResult(StandingRow r, int scored, int conceded, string opponent, int? minute) => r with
    {
        Played = r.Played + 1,
        Win = r.Win + (scored > conceded ? 1 : 0),
        Draw = r.Draw + (scored == conceded ? 1 : 0),
        Lose = r.Lose + (scored < conceded ? 1 : 0),
        GoalsFor = r.GoalsFor + scored,
        GoalsAgainst = r.GoalsAgainst + conceded,
        GoalsDiff = r.GoalsDiff + scored - conceded,
        Points = r.Points + (scored > conceded ? 3 : scored == conceded ? 1 : 0),
        LiveScore = $"{scored}-{conceded}",
        LiveVs = opponent,
        LiveMinute = minute
    };

    /// <summary>
    /// Maçın takımlarını (numara, yoksa ad) içeren grubu seçer; yoksa ilk grubu alır.
    /// Grup adı lig adını tekrarlıyorsa gösterilmez (null).
    /// </summary>
    /// <param name="standings">Ligin önbellekteki puan durumu grupları.</param>
    /// <param name="match">Takımları aranan maç.</param>
    /// <returns>Seçilen grubun puan durumu; grup yoksa ya da 2 takımdan azsa null.</returns>
    public static LeagueStandings? PickGroup(CachedStandings standings, MatchSummary match)
    {
        bool Has(StandingGroup g) => g.Rows.Any(r =>
            (r.TeamId is not null && (r.TeamId == match.HomeTeamId || r.TeamId == match.AwayTeamId)) || r.Team == match.HomeTeam || r.Team == match.AwayTeam);
        var group = standings.Groups.FirstOrDefault(Has) ?? standings.Groups.FirstOrDefault();
        if (group is null || group.Rows.Count < 2)
            return null;

        var name = group.Name is { } n && !RepeatsLeague(n, standings.League) ? n : null;

        return new LeagueStandings(standings.League, name, group.Rows);
    }

    /// <summary>
    /// Grup adının tüm kelimeleri lig adında geçiyorsa grup adı ligi tekrarlıyor sayılır.
    /// Örnek: "UEFA Conference League", "UEFA Europa Conference League" içinde kalır ve gizlenir.
    /// "Group A" ya da "Eastern Conference" gibi lig adında olmayan kelime içeren adlar gösterilir.
    /// </summary>
    /// <param name="group">API'nin grup adı.</param>
    /// <param name="league">Ligin adı.</param>
    /// <returns>Grup adı lig adını tekrarlıyorsa true.</returns>
    public static bool RepeatsLeague(string group, string league)
    {
        static HashSet<string> Words(string s) =>
            s.Split([' ', '-', '/'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToHashSet();
        var words = Words(group);

        return words.Count > 0 && words.IsSubsetOf(Words(league));
    }

    // API kısaltması (G / D / M / F) => kadrodaki mevki adı (ekran aynı çevirileri kullanır); bilinmiyorsa null.
    private static string? RatingPosition(string? pos) => pos?.Trim().ToUpperInvariant() switch
    {
        "G" => "Goalkeeper",
        "D" => "Defender",
        "M" => "Midfielder",
        "F" => "Attacker",
        _ => null
    };

    public async Task<IReadOnlyList<MatchEvent>> GetEventsAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        var finished = MatchStatus.IsFinished(match.Status);
        if (!finished && !MatchStatus.IsLive(match.Status))
            return [];

        var key = CacheKeys.Events(match.Id);
        var cached = await cache.GetAsync<List<MatchEvent>>(key);
        if (cached is not null)
            return cached;

        using var doc = await GetAsync($"fixtures/events?fixture={match.Id}", cancellationToken);
        // Oyuncu değişikliğinde giren/çıkan ayrımı resmi ilk 11'den yapılır; değişiklik yoksa kadro hiç istenmez.
        IReadOnlyList<TeamLineup> lineups = [];
        if (HasSubstitution(doc.RootElement))
        {
            try { lineups = await GetLineupsAsync(match.Id, cancellationToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Lineups for fixture {FixtureId} could not be loaded; substitutions use the default order.", match.Id);
            }
        }

        var events = ParseEvents(doc.RootElement, match, lineups);
        await cache.SetAsync(key, events, finished ? FinishedEventsCacheTtl : LiveEventsCacheTtl);

        return events;
    }

    /*
     * Dakikalık bildirim taraması için: canlı favorilerin hepsi "fixtures?ids=" ile 20'şerli istenir, yani maç sayısından bağımsız olarak genelde tek istek.
     * Yeni durum maç önbelleğine de yazılır (maç sayfası aynı skoru görür). Olaylar yazılmaz: kadrosuz okunduğu için oyuncu değişikliğinde giren / çıkan ayrımı kesin değildir.
     */
    public async Task<IReadOnlyList<LiveSnapshot>> GetLiveSnapshotsAsync(IReadOnlyCollection<int> fixtureIds, CancellationToken cancellationToken)
    {
        var snapshots = new List<LiveSnapshot>();
        var timeZone = Uri.EscapeDataString(_opt.Timezone);
        foreach (var chunk in fixtureIds.Distinct().Chunk(MaxFixtureIds))
        {
            using var doc = await GetAsync($"fixtures?ids={string.Join('-', chunk)}&timezone={timeZone}", cancellationToken);
            foreach (var snapshot in ParseLiveSnapshots(doc.RootElement))
            {
                await cache.SetAsync(CacheKeys.Fixture(snapshot.Match.Id), snapshot.Match, MatchCacheTtl(snapshot.Match, _clock.GetLocalNow()));
                snapshots.Add(snapshot);
            }
        }

        return snapshots;
    }

    public static List<LiveSnapshot> ParseLiveSnapshots(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Array)
            return [];

        return response.EnumerateArray().Select(item =>
        {
            var match = ParseFixture(item);

            return new LiveSnapshot(match, item.TryGetProperty("events", out var events) ? ParseEventItems(events, match, []) : []);
        }).ToList();
    }

    private static bool HasSubstitution(JsonElement root) =>
        root.TryGetProperty("response", out var r) && r.ValueKind == JsonValueKind.Array
        && r.EnumerateArray().Any(e => string.Equals(OptionalString(e, "type"), "subst", StringComparison.OrdinalIgnoreCase));

    /*
     * /fixtures/events cevabı => MatchEvent listesi (zaman sırasıyla; penaltı atışları ve tanınmayan türler atlanır).
     * - Taraf: olayın takımı (id, yoksa ad) ev/deplasmanla eşlenir; eşleşmeyen olay atlanır.
     * - Oyuncu değişikliği: API'nin player/assist alanlarından hangisinin çıkan olduğu sahadaki oyunculardan bulunur (resmi ilk 11 ile başlar, her değişiklikte güncellenir). Kadro yoksa ya da ikisi de belirsizse player = çıkan.
     * - Skor: her golden sonra ev-dep. Kendi kalesine golün hangi takıma yazıldığı iki türlü hesaplanır; maçın güncel skoruyla tutan seçilir (skor bilinmiyorsa gol rakibe yazılır).
     */
    public static List<MatchEvent> ParseEvents(JsonElement root, MatchSummary match, IReadOnlyList<TeamLineup> lineups) =>
        root.TryGetProperty("response", out var response) ? ParseEventItems(response, match, lineups) : [];

    private static List<MatchEvent> ParseEventItems(JsonElement response, MatchSummary match, IReadOnlyList<TeamLineup> lineups)
    {
        if (response.ValueKind != JsonValueKind.Array)
            return [];

        var onPitch = new Dictionary<string, HashSet<int>>
        {
            ["home"] = lineups.FirstOrDefault(l => l.Team == match.HomeTeam)?.Players.Select(p => p.PlayerId).OfType<int>().ToHashSet() ?? [],
            ["away"] = lineups.FirstOrDefault(l => l.Team == match.AwayTeam)?.Players.Select(p => p.PlayerId).OfType<int>().ToHashSet() ?? []
        };

        var raw = response.EnumerateArray()
            .Select((e, index) => (e, index))
            .Select(x =>
            {
                var time = x.e.TryGetProperty("time", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
                var team = x.e.TryGetProperty("team", out var tm) && tm.ValueKind == JsonValueKind.Object ? tm : default;
                var teamId = team.ValueKind == JsonValueKind.Object ? OptionalInt(team, "id") : null;
                var teamName = team.ValueKind == JsonValueKind.Object ? OptionalString(team, "name") : null;
                // Takım numarası ikisinde de varsa numarayla, yoksa adla (aynı kaynak, adlar birebir).
                var side = teamId is not null && match.HomeTeamId is not null
                    ? teamId == match.HomeTeamId ? "home" : teamId == match.AwayTeamId ? "away" : null
                    : teamName == match.HomeTeam ? "home" : teamName == match.AwayTeam ? "away" : null;

                return (x.index, Elapsed: time.ValueKind == JsonValueKind.Object ? OptionalInt(time, "elapsed") : null,
                    Extra: time.ValueKind == JsonValueKind.Object ? OptionalInt(time, "extra") : null, Side: side,
                    Type: OptionalString(x.e, "type") ?? "", Detail: OptionalString(x.e, "detail") ?? "",
                    Comments: OptionalString(x.e, "comments"), Player: Person(x.e, "player"), Assist: Person(x.e, "assist"));
            })
            .Where(x => x.Side is not null && x.Elapsed is not null
                        && !(x.Comments ?? "").Contains("Shootout", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Elapsed).ThenBy(x => x.Extra ?? 0).ThenBy(x => x.index)
            .ToList();

        var events = new List<MatchEvent>();
        foreach (var x in raw)
        {
            var minute = x.Elapsed!.Value;
            var side = x.Side!;
            switch (x.Type.ToLowerInvariant())
            {
                case "goal":
                    var goalType = x.Detail switch
                    {
                        _ when x.Detail.Contains("Missed", StringComparison.OrdinalIgnoreCase) => MatchEventTypes.MissedPenalty,
                        _ when x.Detail.Contains("Own", StringComparison.OrdinalIgnoreCase) => MatchEventTypes.OwnGoal,
                        _ when x.Detail.Contains("Penalty", StringComparison.OrdinalIgnoreCase) => MatchEventTypes.PenaltyGoal,
                        _ => MatchEventTypes.Goal
                    };
                    var assist = goalType == MatchEventTypes.Goal ? x.Assist : default;
                    events.Add(new MatchEvent(minute, x.Extra, side, goalType, x.Player.Name, x.Player.Id, assist.Name, assist.Id));
                    break;
                case "card":
                    var cardType = x.Detail.Contains("Second", StringComparison.OrdinalIgnoreCase) ? MatchEventTypes.SecondYellow
                        : x.Detail.Contains("Red", StringComparison.OrdinalIgnoreCase) ? MatchEventTypes.RedCard
                        : MatchEventTypes.YellowCard;
                    events.Add(new MatchEvent(minute, x.Extra, side, cardType, x.Player.Name, x.Player.Id, Detail: x.Comments));
                    break;
                case "subst":
                    var pitch = onPitch[side];
                    bool playerOn = x.Player.Id is { } pid && pitch.Contains(pid), assistOn = x.Assist.Id is { } aid && pitch.Contains(aid);
                    var (playerIn, playerOut) = assistOn && !playerOn ? (x.Player, x.Assist) : (x.Assist, x.Player);
                    if (playerOut.Id is { } outId)
                        pitch.Remove(outId);

                    if (playerIn.Id is { } inId)
                        pitch.Add(inId);

                    events.Add(new MatchEvent(minute, x.Extra, side, MatchEventTypes.Substitution, playerIn.Name, playerIn.Id, playerOut.Name, playerOut.Id));
                    break;
                case "var":
                    events.Add(new MatchEvent(minute, x.Extra, side, MatchEventTypes.Var, x.Player.Name, x.Player.Id, Detail: x.Detail));
                    break;
            }
        }

        return WithScores(events, match);
    }

    private static (int? Id, string? Name) Person(JsonElement e, string property) =>
        e.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.Object
            ? (OptionalInt(p, "id"), OptionalString(p, "name")?.Trim() is { Length: > 0 } n ? n : null)
            : (null, null);

    // Gollere o andaki skoru yazar; kendi kalesine golün yönü güncel skorla tutan yoruma göre seçilir.
    private static List<MatchEvent> WithScores(List<MatchEvent> events, MatchSummary match)
    {
        List<MatchEvent> Apply(bool ownGoalForOpponent, out (int Home, int Away) final)
        {
            int home = 0, away = 0;
            var result = new List<MatchEvent>(events.Count);
            foreach (var e in events)
            {
                if (e.Type is MatchEventTypes.Goal or MatchEventTypes.PenaltyGoal or MatchEventTypes.OwnGoal)
                {
                    var forHome = e.Side == "home" ^ (e.Type == MatchEventTypes.OwnGoal && ownGoalForOpponent);
                    if (forHome)
                        home++; else away++;

                    result.Add(e with { Score = $"{home}-{away}" });
                }
                else
                    result.Add(e);
            }
            final = (home, away);

            return result;
        }

        var forOpponent = Apply(true, out var finalA);
        if (match.HomeGoals is not { } h || match.AwayGoals is not { } w || finalA == (h, w))
            return forOpponent;

        var forOwnTeam = Apply(false, out var finalB);

        return finalB == (h, w) ? forOwnTeam : forOpponent;
    }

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
        parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? RepairMojibake(v.GetString()) : null;

    private static readonly char[] MojibakeMarkers = ['Ã', 'Â', 'Ä', 'Å'];
    private static readonly System.Text.Encoding StrictUtf8 = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true);

    /*
     * API-Football bazı adları iki kez kodlanmış gönderir: UTF-8 baytları Latin-1 diye okunmuş ("MartÃ\u00adnez" => "Martínez", "MÃ¼ller" => "Müller"). Metinde Ã / Â / Ä / Å varsa ve tüm karakterler tek baytlıksa, baytlar UTF-8 olarak yeniden çözülür; geçerli UTF-8 değilse (ör. gerçekten "JOÃO" yazılmışsa) metin olduğu gibi kalır.
     */
    public static string? RepairMojibake(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOfAny(MojibakeMarkers) < 0 || text.Any(c => c > 0xFF))
            return text;

        try
        {
            var repaired = StrictUtf8.GetString(System.Text.Encoding.Latin1.GetBytes(text));

            return repaired.Length < text.Length ? repaired : text;
        }
        catch (System.Text.DecoderFallbackException)
        {
            return text;
        }
    }

    private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var res = await http.GetAsync(path, cancellationToken);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogError("API-Football HTTP request to {Path} failed with status code {StatusCode}", path, (int)res.StatusCode);
            throw new ForecastException(Lang.T($"API-Football HTTP {(int)res.StatusCode} döndü.", $"API-Football returned HTTP {(int)res.StatusCode}."));
        }

        var doc = JsonDocument.Parse(TeamNames.Fix(await res.Content.ReadAsStringAsync(cancellationToken)));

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
     * Uygulama arızası olmayan, beklenen API-Football hataları 5xx yerine 4xx döner; böylece hata maili tetiklenmez (ExceptionMiddleware yalnızca 5xx'i mailler) ve kullanıcı anlaşılır bir mesaj görür.
     * - plan: ücretsiz plan bu tarihi vermiyor (ör. yarından sonrası) => 400.
     * - requests: günlük istek kotası doldu => 429 (kota uyarısını ApiFootballQuotaTracker ayrıca, günde bir kez mailler).
     * - rateLimit: dakikalık sınır aşıldı => 429.
     */
    private static ForecastException? KnownError(JsonElement errors)
    {
        if (errors.ValueKind != JsonValueKind.Object)
            return null;

        // Seçili kaynak Bzzoiro ve iki kaynak da cevap veremedi (FootballSourceHandler).
        if (errors.TryGetProperty("bzzoiro", out _))
            return new ForecastException(Lang.T(
                "Futbol verisi kaynağına ulaşılamadı; biraz sonra tekrar deneyin.",
                "The football data source could not be reached; please try again shortly."));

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
        // İlk yarı skoru: score.halftime (ilk yarı bitmeden null).
        var halftime = item.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Object
                       && sc.TryGetProperty("halftime", out var ht) && ht.ValueKind == JsonValueKind.Object ? ht : default;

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
            OptionalInt(teams.GetProperty("away"), "id"),
            halftime.ValueKind == JsonValueKind.Object ? OptionalInt(halftime, "home") : null,
            halftime.ValueKind == JsonValueKind.Object ? OptionalInt(halftime, "away") : null,
            VenueText(fixture, "name"),
            VenueText(fixture, "city"),
            ParseRefereeCountry(fixture),
            OptionalInt(league, "id"),
            OptionalInt(league, "season"),
            OptionalString(league, "round") is { Length: > 0 } round ? round.Trim() : null);
    }

    // fixture.venue.name / city; boş ya da yoksa null. Şehir bazen "Istanbul, Turkey" gibi ülke ekli gelir, ek atılır.
    private static string? VenueText(JsonElement fixture, string field)
    {
        if (!fixture.TryGetProperty("venue", out var v) || v.ValueKind != JsonValueKind.Object
            || !v.TryGetProperty(field, out var f) || f.ValueKind != JsonValueKind.String)

            return null;

        var text = f.GetString()!.Trim();
        if (field == "city")
            text = text.Split(',', 2)[0].Trim();

        return text.Length == 0 ? null : text;
    }

    // "Halil Umut Meler, Turkey" => "Halil Umut Meler". Atama açıklanmadıysa alan null veya boş gelir.
    public static string? ParseReferee(JsonElement fixture)
    {
        if (!fixture.TryGetProperty("referee", out var r) || r.ValueKind != JsonValueKind.String)
            return null;

        var name = r.GetString()!.Split(',', 2)[0].Trim();

        return name.Length == 0 ? null : name;
    }

    // "Halil Umut Meler, Turkey" => "tr" (bayrak kodu, CountryCodes). Ülke eki yoksa ya da tanınmıyorsa null.
    public static string? ParseRefereeCountry(JsonElement fixture)
    {
        if (!fixture.TryGetProperty("referee", out var r) || r.ValueKind != JsonValueKind.String)
            return null;

        var parts = r.GetString()!.Split(',', 2);

        return parts.Length == 2 ? CountryCodes.FromName(parts[1]) : null;
    }

    private static int? OptionalInt(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
}