using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using MatchForecast.Data.Entity;

namespace MatchForecast.Infrastructure.FootballSource;

/// <summary>
/// API-Football'dan okuma; yalnızca numara eşlemek için kullanılır.
/// </summary>
/// <param name="path">Yol ve sorgu (ör. "fixtures?date=2026-12-30").</param>
/// <param name="cancellationToken">İptal tokenı.</param>
/// <returns>Cevap; hata, kota ya da plan kısıtı varsa null.</returns>
public delegate Task<JsonObject?> ApiFootballReader(string path, CancellationToken cancellationToken);

/*
 * API-Football biçimindeki isteği Bzzoiro'dan karşılar: aynı uç nokta ve parametreler, aynı JSON biçimi. Ayrıştırma, önbellek ve hesaplar bu yüzden iki kaynakta da aynı kodla çalışır (v2 dahil).
 * Alan biçimleri Bzzoiro'nun OpenAPI şemasından alındı (https://sports.bzzoiro.com/api/schema/).
 * Karşılığı olmayan ya da eşleşmeyen istekte null döner; FootballSourceHandler o isteği API-Football'a gönderir.
 * Bzzoiro'nun vermediği bilgiler boş kalır: ilk yarı oranı, iç saha / deplasman puan tablosu, atılan penaltı sayısı (oyuncu sezonu; eksik oyuncu aramasında sorulur, PenaltyResearch).
 */
public sealed class BzzoiroFootball(BzzoiroClient api, FootballLinks links, TimeProvider clock, ILogger<BzzoiroFootball> logger)
{
    private const int MaxPages = 10;
    private const int Parallel = 6;
    // Kota bu yüzdenin altındayken geçmişi tamamlayan toplu istekler (sezon istatistiği, hakem kartları) yapılmaz.
    private const int BulkQuotaPercent = 20;
    private static readonly TimeSpan LiveTtl = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ShortTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DayTtl = TimeSpan.FromDays(1);
    private static readonly TimeSpan ReferenceTtl = TimeSpan.FromDays(30);
    // Bitmiş maçın verisi birkaç saat düzeltilir; sonra değişmez.
    private static readonly TimeSpan SettleTime = TimeSpan.FromHours(8);
    // Bu kadar eski maçın kendisi de değişmez (skor, takımlar).
    private static readonly TimeSpan OldMatch = TimeSpan.FromDays(3);
    // Sorulan uygulama numarası; Bzzoiro'dan gelen maça eklenir.
    private const string CanonicalField = "canonical_id";
    // API-Football'a ulaşılamadıysa ya da maç bulunamadıysa bu süre yeniden denenmez.
    private static readonly TimeSpan LookupPause = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<int, DateTimeOffset> _unresolved = new();
    private readonly SemaphoreSlim _linkGate = new(1, 1);
    private DateTimeOffset _apiFootballPausedUntil = DateTimeOffset.MinValue;

    /// <summary>
    /// İsteği Bzzoiro'dan karşılar.
    /// </summary>
    /// <param name="route">API-Football uç noktası (ör. "fixtures/lineups").</param>
    /// <param name="query">Sorgu parametreleri.</param>
    /// <param name="apiFootball">Numara eşlemesi için API-Football okuyucusu.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>API-Football biçiminde "response" dizisi; karşılanamıyorsa null.</returns>
    public async Task<JsonArray?> TryAsync(string route, IReadOnlyDictionary<string, string> query, ApiFootballReader apiFootball, CancellationToken cancellationToken)
    {
        await links.LoadAsync(cancellationToken);
        var call = new Call(query, apiFootball, cancellationToken);

        return route switch
        {
            "fixtures" when query.ContainsKey("date") => await DayAsync(call),
            "fixtures" when query.ContainsKey("id") => await FixtureAsync(call),
            "fixtures" when query.ContainsKey("ids") => await FixturesAsync(call),
            "fixtures" when query.ContainsKey("league") => await SeasonAsync(call),
            "fixtures" when query.ContainsKey("team") => await TeamFixturesAsync(call),
            "fixtures/headtohead" => await HeadToHeadAsync(call),
            "fixtures/events" => await WithFixtureAsync(call, EventsAsync),
            "fixtures/statistics" => await WithFixtureAsync(call, StatisticsAsync),
            "fixtures/lineups" => await WithFixtureAsync(call, LineupsAsync),
            "fixtures/players" => await WithFixtureAsync(call, PlayersAsync),
            "injuries" => await WithFixtureAsync(call, InjuriesAsync),
            "odds" => await WithFixtureAsync(call, OddsAsync),
            "players/squads" => await WithTeamAsync(call, SquadAsync),
            "coachs" => await WithTeamAsync(call, CoachAsync),
            "players" => await WithTeamAsync(call, PlayerSeasonAsync),
            "standings" => await StandingsAsync(call),
            _ => null
        };
    }

    private sealed record Call(IReadOnlyDictionary<string, string> Query, ApiFootballReader ApiFootball, CancellationToken Token)
    {
        public int? Int(string name) => Query.TryGetValue(name, out var v) && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

        public string TimezoneSuffix => Query.TryGetValue("timezone", out var zone) ? $"&timezone={Uri.EscapeDataString(zone)}" : "";

        public TimeZoneInfo Zone => Query.TryGetValue("timezone", out var zone) && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var found) ? found : TimeZoneInfo.Utc;
    }

    // ---- Maçlar ----

    private async Task<JsonArray?> DayAsync(Call call)
    {
        if (!DateOnly.TryParseExact(call.Query["date"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return null;

        var events = (await DayEventsAsync(date, call.Token)).Where(e => LocalDate(e, call.Zone) == date).ToList();
        await LinkAsync(events, [$"fixtures?date={date:yyyy-MM-dd}{call.TimezoneSuffix}"], call);

        return await ItemsAsync(events, call, names: Names.Cached);
    }

    // Bzzoiro günleri UTC'dir; yerel günün tamamı için önceki gün de istenir.
    private Task<List<JsonObject>> DayEventsAsync(DateOnly date, CancellationToken cancellationToken) =>
        api.GetAllAsync($"events/?date_from={date.AddDays(-1):yyyy-MM-dd}&date_to={date:yyyy-MM-dd}", LiveTtl, MaxPages, cancellationToken);

    /// <summary>
    /// Maç Bzzoiro'da var mı (başlama saati ve iki takıma göre).
    /// </summary>
    /// <param name="fixture">API-Football'daki maç.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Varsa true.</returns>
    public async Task<bool> HasMatchAsync(SourceFixture fixture, CancellationToken cancellationToken)
    {
        var events = await DayEventsAsync(DateOnly.FromDateTime(FootballLinks.Local(fixture.Kickoff)), cancellationToken);
        var named = events.Where(e => Int(e, "id") is not null && Text(e, "home_team") is not null && Text(e, "away_team") is not null).Select(Fixture).ToList();

        return FixtureMatcher.Match(named, [fixture], id => links.ByBzzoiro(FootballLinkKind.Team, id)?.ApiFootballId).Count > 0;
    }

    private static SourceFixture Fixture(JsonObject e) =>
        new(Int(e, "id")!.Value, Kickoff(e), Int(e, "home_team_id"), Text(e, "home_team")!, Int(e, "away_team_id"), Text(e, "away_team")!, Int(e, "league_id"));

    private async Task<JsonArray?> FixtureAsync(Call call)
    {
        if (call.Int("id") is not { } id || await EventAsync(id, call) is not { } match)
            return null;

        return await ItemsAsync([match], call, Names.Fetch);
    }

    /*
     * Birden çok maç, olayları ve (bittiyse) istatistikleriyle: sonuç toplama, canlı bildirim, sezon istatistiği. Eşlenemeyen maçlar API-Football'dan eklenir.
     * Saat dilimi olmayan istek geçmişi tamamlayan toplu istektir (ApiFootballOddsProvider: sezon istatistiği, kart sayıları); günlük kota azaldıysa bekletilir.
     */
    private async Task<JsonArray?> FixturesAsync(Call call)
    {
        var ids = call.Query["ids"].Split('-').Select(x => int.TryParse(x, out var n) ? n : 0).Where(n => n > 0).Distinct().ToList();
        if (!call.Query.ContainsKey("timezone") && api.LastQuota is { Limit: > 0 } q && q.Remaining * 100 < q.Limit * BulkQuotaPercent
            && q.At.UtcDateTime.Date == clock.GetUtcNow().UtcDateTime.Date)
            throw new BzzoiroException($"Bzzoiro bulk requests are paused: {q.Remaining} of {q.Limit} requests left today.");

        var found = new ConcurrentDictionary<int, JsonObject>();
        await EachAsync(ids, async id =>
        {
            if (await EventAsync(id, call) is { } match)
                found[id] = match;
        }, call.Token);
        var matches = ids.Where(found.ContainsKey).Select(id => found[id]).ToList();
        var missing = ids.Where(id => !found.ContainsKey(id) && !FootballIds.IsBzzoiro(id)).ToList();

        var items = await ItemsAsync(matches, call, Names.Cached);
        await EachAsync(items.Select((item, i) => (Item: (JsonObject)item!, Match: matches[i])), async x =>
        {
            var status = Status(x.Match).Short;
            if (status is "NS" or "PST" or "CANC")
                return;

            x.Item["events"] = await EventsAsync(x.Match, call);
            if (status is "FT" or "AET" or "PEN")
                x.Item["statistics"] = await StatisticsAsync(x.Match, call);
        }, call.Token);

        if (missing.Count > 0 && await call.ApiFootball($"fixtures?ids={string.Join('-', missing)}{call.TimezoneSuffix}", call.Token) is { } rest
            && rest["response"] is JsonArray others)
            foreach (var other in others.ToList())
                items.Add(other?.DeepClone());

        return items;
    }

    private async Task<JsonArray?> SeasonAsync(Call call)
    {
        if (call.Int("league") is not { } league || call.Int("season") is not { } season || await LeagueIdAsync(league, call.Token) is not { } id
            || await SeasonIdAsync(id, season, call.Token) is not { } seasonId)

            return null;

        var events = await api.GetAllAsync($"events/?season_id={seasonId}&status=finished", ShortTtl, MaxPages, call.Token);
        await LinkAsync(events, FootballIds.IsBzzoiro(league) ? [] : [$"fixtures?league={league}&season={season}{call.TimezoneSuffix}"], call);
        // Hakem adları lig listesinden tek seferde gelir; listede olmayan hakem boş kalır.
        var referees = (await api.GetAllAsync($"referees/?league_id={id}", DayTtl, 3, call.Token))
            .Where(r => Int(r, "id") is not null).DistinctBy(r => Int(r, "id")).ToDictionary(r => Int(r, "id")!.Value);

        return await ItemsAsync(events, call, Names.Cached, referees);
    }

    private async Task<JsonArray?> TeamFixturesAsync(Call call)
    {
        if (call.Int("team") is not { } team || TeamId(team) is not { } id)
            return null;

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        List<JsonObject> events;
        string linkPath;
        if (call.Int("next") is { } next)
        {
            events = (await api.GetAllAsync($"teams/{id}/fixtures/?date_from={today:yyyy-MM-dd}&date_to={today.AddDays(90):yyyy-MM-dd}", ShortTtl, 1, call.Token))
                .Where(e => Status(e).Short == "NS" && Kickoff(e) > clock.GetUtcNow()).OrderBy(Kickoff).Take(next).ToList();
            linkPath = $"fixtures?team={team}&next=10{call.TimezoneSuffix}";
        }
        else if (call.Int("last") is { } last)
        {
            events = (await api.GetAllAsync($"teams/{id}/fixtures/?date_from={today.AddDays(-300):yyyy-MM-dd}&date_to={today:yyyy-MM-dd}&status=finished", ShortTtl, 1, call.Token))
                .OrderByDescending(Kickoff).Take(last).ToList();
            linkPath = $"fixtures?team={team}&last=50{call.TimezoneSuffix}";
        }
        else
            return null;

        await LinkAsync(events, FootballIds.IsBzzoiro(team) ? [] : [linkPath], call);

        // Stat adı tarafsız saha ve deplasman yolu hesabında kullanılır.
        return await ItemsAsync(events, call, Names.FetchVenues);
    }

    private async Task<JsonArray?> HeadToHeadAsync(Call call)
    {
        var teams = call.Query.GetValueOrDefault("h2h", "").Split('-').Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
        if (teams.Length != 2 || TeamId(teams[0]) is not { } home || TeamId(teams[1]) is not { } away)
            return null;

        var from = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddYears(-6);
        var events = (await api.GetAllAsync($"events/?team_id={home}&status=finished&date_from={from:yyyy-MM-dd}", DayTtl, 3, call.Token))
            .Where(e => Int(e, "home_team_id") == away || Int(e, "away_team_id") == away)
            .OrderByDescending(Kickoff).Take(call.Int("last") ?? 10).ToList();
        await LinkAsync(events, teams.Any(FootballIds.IsBzzoiro) ? [] : [$"fixtures/headtohead?h2h={teams[0]}-{teams[1]}&last=20{call.TimezoneSuffix}"], call);

        return await ItemsAsync(events, call, Names.FetchVenues);
    }

    private enum Names
    {
        // Hakem ve stat adı yalnızca daha önce alındıysa yazılır; kalabalık listede maç başına istek yapılmaz.
        Cached,
        FetchVenues,
        Fetch
    }

    private async Task<JsonArray> ItemsAsync(IReadOnlyList<JsonObject> events, Call call, Names names, Dictionary<int, JsonObject>? referees = null)
    {
        var venues = new ConcurrentDictionary<int, JsonObject?>();
        var people = new ConcurrentDictionary<int, JsonObject?>();
        if (names != Names.Cached)
            await EachAsync(events.Select(e => Int(e, "venue_id")).OfType<int>().Distinct(), async id => venues[id] = await ReferenceAsync($"venues/{id}/", call.Token), call.Token);

        if (names == Names.Fetch)
            await EachAsync(events.Select(e => Int(e, "referee_id")).OfType<int>().Distinct(), async id => people[id] = await ReferenceAsync($"referees/{id}/", call.Token), call.Token);

        var leagues = await LeaguesAsync(call.Token);
        var items = new JsonArray();
        foreach (var e in events)
        {
            var referee = Int(e, "referee_id") is { } r ? referees?.GetValueOrDefault(r) ?? people.GetValueOrDefault(r) : null;
            var venue = Int(e, "venue_id") is { } v ? venues.GetValueOrDefault(v) : null;
            items.Add(await ItemAsync(e, leagues, referee, venue, call));
        }

        return items;
    }

    // Ad bilgisi bulunamazsa maç yine de döner.
    private async Task<JsonObject?> ReferenceAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await api.GetAsync(path, ReferenceTtl, cancellationToken);
        }
        catch (BzzoiroException ex)
        {
            logger.LogWarning(ex, "Bzzoiro {Path} could not be read.", path);

            return null;
        }
    }

    private async Task<JsonObject> ItemAsync(JsonObject e, IReadOnlyDictionary<int, JsonObject> leagues, JsonObject? referee, JsonObject? venue, Call call)
    {
        var id = Int(e, "id")!.Value;
        var status = Status(e);
        var kickoff = TimeZoneInfo.ConvertTime(Kickoff(e), call.Zone);
        var league = LeagueOf(Int(e, "league_id"), leagues);
        var (home, away) = (Side(e, "home"), Side(e, "away"));
        var (homeGoals, awayGoals) = (Int(e, "home_score"), Int(e, "away_score"));
        // home_score 90 dakikanın skorudur; uzatma golleri ayrı gelir.
        var (homeTotal, awayTotal) = (homeGoals + (Int(e["extra_time_score"], "home") ?? 0), awayGoals + (Int(e["extra_time_score"], "away") ?? 0));
        var (homePens, awayPens) = (Int(e["penalty_shootout"], "home"), Int(e["penalty_shootout"], "away"));
        var lead = status.Short is "FT" or "AET" or "PEN" ? homeTotal - awayTotal is { } d && d != 0 ? d : homePens - awayPens : null;
        var country = Text(referee, "country");

        return new JsonObject
        {
            ["fixture"] = new JsonObject
            {
                ["id"] = Int(e, CanonicalField) ?? links.ByBzzoiro(FootballLinkKind.Fixture, id)?.CanonicalId ?? FootballIds.Offset + id,
                ["referee"] = Text(referee, "name") is { } name ? country is null ? name : $"{name}, {KnownLeagues.Country(country)}" : null,
                ["date"] = kickoff.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
                ["timestamp"] = kickoff.ToUnixTimeSeconds(),
                ["venue"] = new JsonObject { ["name"] = Text(venue, "name"), ["city"] = Text(venue, "city") },
                ["status"] = new JsonObject { ["short"] = status.Short, ["elapsed"] = status.Elapsed, ["extra"] = status.Extra }
            },
            ["league"] = new JsonObject
            {
                ["id"] = league.Id,
                ["name"] = league.Name,
                ["country"] = league.Country,
                ["season"] = await SeasonYearAsync(e, leagues, call.Token),
                ["round"] = Round(e)
            },
            ["teams"] = new JsonObject { ["home"] = TeamNode(home, lead is { } h && h != 0 ? h > 0 : null), ["away"] = TeamNode(away, lead is { } a && a != 0 ? a < 0 : null) },
            ["goals"] = new JsonObject { ["home"] = homeTotal, ["away"] = awayTotal },
            ["score"] = new JsonObject
            {
                ["halftime"] = new JsonObject { ["home"] = Int(e, "home_score_ht"), ["away"] = Int(e, "away_score_ht") },
                ["fulltime"] = new JsonObject
                {
                    ["home"] = status.Finished ? homeGoals : null,
                    ["away"] = status.Finished ? awayGoals : null
                },
                ["penalty"] = new JsonObject { ["home"] = homePens, ["away"] = awayPens }
            }
        };
    }

    private static JsonObject TeamNode((int Id, string Name) team, bool? winner = null) => new()
    {
        ["id"] = team.Id == 0 ? null : team.Id,
        ["name"] = team.Name,
        ["logo"] = team.Id == 0 ? null : FootballIds.TeamLogo(team.Id),
        ["winner"] = winner
    };

    private (int Id, string Name) Side(JsonObject e, string side) => Team(Int(e, $"{side}_team_id"), Text(e, $"{side}_team") ?? "");

    // Eşlenmiş takımda API-Football adı kullanılır: kayıtlı tahmin, kadro ve olaylar takım adıyla karşılaştırılır.
    private (int Id, string Name) Team(int? id, string name) =>
        id is not { } n ? (0, name) : links.ByBzzoiro(FootballLinkKind.Team, n) is { ApiFootballId: { } api } link ? (api, link.Name) : (FootballIds.Offset + n, name);

    private int? TeamId(int canonical) =>
        FootballIds.IsBzzoiro(canonical) ? canonical - FootballIds.Offset : links.ByApiFootball(FootballLinkKind.Team, canonical)?.BzzoiroId;

    private static readonly HashSet<string> LivePeriods = ["1st_half", "halftime", "2nd_half", "extra_time", "penalties"];

    /// <summary>
    /// Maç durumu, API-Football kısaltmasıyla.
    /// </summary>
    /// <param name="e">Bzzoiro maçı.</param>
    /// <returns>Durum kodu, dakika ve uzatma dakikası.</returns>
    public static (string Short, int? Elapsed, int? Extra, bool Finished) Status(JsonObject e)
    {
        var status = Text(e, "status") ?? "";
        var period = Text(e, "period") ?? "";
        if (status is "finished" or "aet")
        {
            var code = Int(e["penalty_shootout"], "home") is not null ? "PEN" : status == "aet" || Int(e["extra_time_score"], "home") is not null ? "AET" : "FT";

            return (code, code == "FT" ? 90 : 120, null, true);
        }

        if (status == "postponed")
            return ("PST", null, null, false);

        if (status == "cancelled")
            return ("CANC", null, null, false);

        if (LivePeriods.Contains(status))
            period = status;
        else if (status is not ("live" or "inprogress"))
            return ("NS", null, null, false);

        var minute = Int(e, "current_minute");
        // Dakika devrenin başından sayılmış gelirse maç dakikasına çevrilir.
        (string Code, int Start, int End) part = period switch
        {
            "halftime" => ("HT", 45, 45),
            "2nd_half" => ("2H", 45, 90),
            "extra_time" => ("ET", 90, 120),
            "penalties" => ("P", 120, 120),
            _ => ("1H", 0, 45)
        };
        if (part.Code is "HT" or "P")
            return (part.Code, part.End, null, false);

        if (minute is not { } m)
            return (part.Code, null, null, false);

        if (m < part.Start)
            m += part.Start;

        return (part.Code, Math.Min(m, part.End), m > part.End ? m - part.End : null, false);
    }

    /// <summary>
    /// Tur adı, API-Football biçiminde: lig haftası "Regular Season - 15", diğerleri aşama adı.
    /// </summary>
    /// <param name="e">Bzzoiro maçı.</param>
    /// <returns>Tur adı; bilinmiyorsa null.</returns>
    public static string? Round(JsonObject e)
    {
        var stage = Text(e, "stage") ?? "";
        var number = Int(e, "round_number");
        if (stage == "regular-season")
            return number is null ? "Regular Season" : $"Regular Season - {number}";

        if (stage == "league-phase")
            return number is null ? "League Stage" : $"League Stage - {number}";

        if (stage == "group-stage" || Text(e, "group_name") is not null)
            return number is null ? "Group Stage" : $"Group Stage - {number}";

        var name = Text(e, "stage_name") ?? Text(e, "round_name");
        // Şampiyonluk / düşme grubu gibi ek lig aşamaları da haftayla sayılır; eleme turlarında numara yazılmaz (lig haftası sanılır).
        return number is not null && name is not null && (stage.Contains("championship") || stage.Contains("relegation")) && !stage.Contains("final") ? $"{name} - {number}" : name;
    }

    // ---- Maç ayrıntıları ----

    private async Task<JsonArray?> WithFixtureAsync(Call call, Func<JsonObject, Call, Task<JsonArray>> read) =>
        call.Int("fixture") is { } id && await EventAsync(id, call) is { } match ? await read(match, call) : null;

    /*
     * Maçın güncel hali. Yakın tarihli maç günün listesinden alınır: liste zaten okunuyordur ve canlı takipte maç başına istek gerekmez.
     */
    private async Task<JsonObject?> EventAsync(int canonical, Call call)
    {
        if (await FixtureIdAsync(canonical, call) is not { } id)
            return null;

        var age = links.ByBzzoiro(FootballLinkKind.Fixture, id)?.Kickoff is { } kickoff ? FootballLinks.Local(clock.GetUtcNow()) - kickoff : (TimeSpan?)null;
        JsonObject? match = null;
        if (age is { } a && Math.Abs(a.TotalHours) < 20)
            match = (await DayEventsAsync(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), call.Token)).Find(e => Int(e, "id") == id);

        match ??= await api.GetAsync($"events/{id}/", age > OldMatch ? ReferenceTtl : LiveTtl, call.Token);
        // Ertelenen maç Bzzoiro'da yeni kayıtla sürer; kayıtlı tahmin ve favori eski numarayla yeni maçı izler.
        if (Int(match, "replaced_by") is { } replacement && await api.GetAsync($"events/{replacement}/", LiveTtl, call.Token) is { } moved)
            match = moved;

        if (match is not null)
            match[CanonicalField] = canonical;

        return match;
    }

    private async Task<int?> FixtureIdAsync(int canonical, Call call)
    {
        if (links.ByCanonical(FootballLinkKind.Fixture, canonical) is { } link)
            return link.BzzoiroId;

        if (FootballIds.IsBzzoiro(canonical))
            return canonical - FootballIds.Offset;

        if (_unresolved.TryGetValue(canonical, out var until) && until > clock.GetUtcNow())
            return null;

        // Kaynak değişmeden önce kaydedilmiş maç: gününün maçları eşlenince numarası bulunur.
        var kickoff = await links.StoredKickoffAsync(canonical, call.Token);
        if (kickoff is null && await ReadApiFootballAsync($"fixtures?id={canonical}", call) is [JsonObject found])
            kickoff = ApiFixture(found)?.Kickoff;

        if (kickoff is { } time)
        {
            var date = DateOnly.FromDateTime(time.UtcDateTime);
            var events = (await DayEventsAsync(date, call.Token)).Where(e => DateOnly.FromDateTime(Kickoff(e).UtcDateTime) == date).ToList();
            await LinkAsync(events, [$"fixtures?date={date:yyyy-MM-dd}&timezone=UTC"], call);
        }

        if (links.ByCanonical(FootballLinkKind.Fixture, canonical)?.BzzoiroId is { } id)
            return id;

        _unresolved[canonical] = clock.GetUtcNow() + LookupPause;

        return null;
    }

    private TimeSpan DetailTtl(JsonObject match) =>
        !Status(match).Finished ? LiveTtl : clock.GetUtcNow() - Kickoff(match) > SettleTime ? ReferenceTtl : ShortTtl;

    // Anlatım (commentary) kullanılır: gol, kart ve değişikliklerin türü, dakikası ve oyuncu numaraları şemada açıkça tanımlı.
    private async Task<JsonArray> EventsAsync(JsonObject match, Call call)
    {
        var result = new JsonArray();
        if (Status(match).Short == "NS")
            return result;

        var doc = await api.GetAsync($"events/{Int(match, "id")}/commentary/", DetailTtl(match), call.Token);
        foreach (var line in (doc?["commentary"] as JsonArray ?? []).OfType<JsonObject>())
        {
            (string Type, string Detail)? kind = Text(line, "type") switch
            {
                "goal" => ("Goal", "Normal Goal"),
                "penalty_goal" => ("Goal", "Penalty"),
                "own_goal" => ("Goal", "Own Goal"),
                "penalty_missed" => ("Goal", "Missed Penalty"),
                "yellow_card" => ("Card", "Yellow Card"),
                "second_yellow_card" => ("Card", "Second Yellow card"),
                "red_card" => ("Card", "Red Card"),
                "substitution" => ("subst", "Substitution"),
                "var" => ("Var", VarDetail(Text(line, "text"))),
                _ => null
            };
            if (kind is not { } k || Text(line, "team") is not ("home" or "away") || Int(line, "minute") is not { } minute)
                continue;

            var team = Side(match, Text(line, "team")!);
            result.Add(new JsonObject
            {
                ["time"] = new JsonObject { ["elapsed"] = minute, ["extra"] = Int(line, "added_time") },
                ["team"] = new JsonObject { ["id"] = team.Id == 0 ? null : team.Id, ["name"] = team.Name },
                ["player"] = Person(line["player"]),
                ["assist"] = Person(line["related_player"]),
                ["type"] = k.Type,
                ["detail"] = k.Detail
            });
        }

        return result;
    }

    // API-Football'un kısa VAR ifadeleri; tanınmayan kararda Bzzoiro'nun cümlesi kalır.
    private static string VarDetail(string? text)
    {
        var t = text?.ToLowerInvariant() ?? "";
        var rejected = t.Contains("cancel") || t.Contains("disallow") || t.Contains("no goal") || t.Contains("overturn") || t.Contains("no penalty") || t.Contains("not awarded");
        if (t.Contains("penalty"))
            return rejected ? "Penalty cancelled" : "Penalty confirmed";

        if (t.Contains("goal"))
            return rejected ? "Goal cancelled" : "Goal confirmed";

        return text ?? "";
    }

    private static JsonObject Person(JsonNode? player) => new()
    {
        ["id"] = Int(player, "id") is { } id ? FootballIds.Offset + id : null,
        ["name"] = Text(player, "name")
    };

    private async Task<JsonArray> StatisticsAsync(JsonObject match, Call call)
    {
        var stats = (await api.GetAsync($"events/{Int(match, "id")}/stats/", DetailTtl(match), call.Token))?["stats"] as JsonObject;
        if (stats?["home"] is not JsonObject { Count: > 0 } home || stats["away"] is not JsonObject { Count: > 0 } away)
            return [];

        JsonObject Row(string side, JsonObject s)
        {
            var team = Side(match, side);
            var values = new JsonArray();
            void Add(string type, JsonNode? value) => values.Add(new JsonObject { ["type"] = type, ["value"] = value });
            Add("Total Shots", Int(s, "total_shots"));
            Add("Shots on Goal", Int(s, "shots_on_target"));
            Add("Ball Possession", Int(s, "ball_possession") is { } p ? $"{p}%" : null);
            Add("Corner Kicks", Int(s, "corner_kicks"));
            Add("Yellow Cards", Int(s, "yellow_cards"));
            Add("Red Cards", Int(s, "red_cards"));
            Add("Fouls", Int(s, "fouls"));
            Add("Offsides", Int(s, "offsides"));
            Add("expected_goals", Number(s["xg"], "actual") is { } xg ? xg.ToString("0.00", CultureInfo.InvariantCulture) : null);

            return new JsonObject { ["team"] = new JsonObject { ["id"] = team.Id == 0 ? null : team.Id, ["name"] = team.Name }, ["statistics"] = values };
        }

        return [Row("home", home), Row("away", away)];
    }

    // Kadro cevabı maçtan önce değişir; açıklanmış kadro değişmez.
    private Task<JsonObject?> LineupDocAsync(JsonObject match, Call call) =>
        api.GetAsync($"events/{Int(match, "id")}/lineups/", Status(match).Finished ? DetailTtl(match) : TimeSpan.FromMinutes(1), call.Token);

    // Yalnızca açıklanmış kadro verilir: Bzzoiro'nun kendi tahmini (predicted) resmi kadro gibi gösterilmemeli.
    private async Task<JsonArray> LineupsAsync(JsonObject match, Call call)
    {
        var doc = await LineupDocAsync(match, call);
        if (Text(doc, "lineup_status") != "confirmed" || doc!["lineups"] is not JsonObject lineups)
            return [];

        var result = new JsonArray();
        foreach (var side in (string[])["home", "away"])
        {
            if (lineups[side] is not JsonObject lineup)
                continue;

            var team = Side(match, side);
            // Saha çizimi kaleciden hücuma sıralı oyuncu bekler.
            var starters = Players(lineup, "players").OrderBy(p => "GDMF".IndexOf(Position(p) ?? "Z", StringComparison.Ordinal) is var i && i < 0 ? 9 : i);
            result.Add(new JsonObject
            {
                ["team"] = new JsonObject { ["id"] = team.Id == 0 ? null : team.Id, ["name"] = team.Name },
                ["formation"] = Text(lineup, "formation"),
                ["coach"] = new JsonObject { ["name"] = Text(match[$"{side}_coach"], "name") },
                ["startXI"] = new JsonArray(starters.Select(LineupPlayer).ToArray()),
                ["substitutes"] = new JsonArray(Players(lineup, "substitutes").Select(LineupPlayer).ToArray())
            });
        }

        return result;
    }

    private static IEnumerable<JsonObject> Players(JsonObject lineup, string field) => (lineup[field] as JsonArray ?? []).OfType<JsonObject>();

    private static JsonNode? LineupPlayer(JsonObject p) => new JsonObject
    {
        ["player"] = new JsonObject { ["id"] = PlayerId(p), ["name"] = Text(p, "name"), ["number"] = Int(p, "jersey_number"), ["pos"] = Position(p) }
    };

    private static int? PlayerId(JsonObject p) => Int(p, "id") is { } id ? FootballIds.Offset + id : null;

    // "G", "Goalkeeper", "FW" => ilk harf; tanınmıyorsa null.
    private static string? Position(JsonObject p) =>
        Text(p, "position") is { } pos && char.ToUpperInvariant(pos[0]) is var c && "GDMF".Contains(c) ? c.ToString() : null;

    private async Task<JsonArray> PlayersAsync(JsonObject match, Call call)
    {
        var rows = ((await api.GetAsync($"events/{Int(match, "id")}/player-stats/", DetailTtl(match), call.Token))?["player_stats"] as JsonArray ?? [])
            .OfType<JsonObject>().Where(r => Int(r, "player_id") is not null).DistinctBy(r => Int(r, "player_id")).ToDictionary(r => Int(r, "player_id")!.Value);
        if (rows.Count == 0 || (await LineupDocAsync(match, call))?["lineups"] is not JsonObject lineups)
            return [];

        var result = new JsonArray();
        foreach (var side in (string[])["home", "away"])
        {
            var players = new JsonArray();
            foreach (var (field, substitute) in ((string, bool)[])[("players", false), ("substitutes", true)])
                foreach (var p in lineups[side] is JsonObject lineup ? Players(lineup, field) : [])
                {
                    if (Int(p, "id") is not { } id || rows.GetValueOrDefault(id) is not { } s || Int(s, "minutes_played") is not > 0)
                        continue;

                    players.Add(new JsonObject
                    {
                        ["player"] = new JsonObject { ["id"] = FootballIds.Offset + id, ["name"] = Text(p, "name"), ["photo"] = FootballIds.PlayerPhoto(FootballIds.Offset + id) },
                        ["statistics"] = new JsonArray(new JsonObject
                        {
                            ["games"] = new JsonObject
                            {
                                ["minutes"] = Int(s, "minutes_played"),
                                ["number"] = Int(p, "jersey_number"),
                                ["position"] = Position(p),
                                ["rating"] = Number(s, "rating") is { } rating ? rating.ToString("0.0#", CultureInfo.InvariantCulture) : null,
                                ["captain"] = p["captain"] is JsonValue c && c.TryGetValue(out bool captain) && captain,
                                ["substitute"] = substitute
                            },
                            ["goals"] = new JsonObject { ["total"] = Int(s, "goals"), ["assists"] = Int(s, "goal_assist") }
                        })
                    });
                }

            var team = Side(match, side);
            result.Add(new JsonObject { ["team"] = new JsonObject { ["id"] = team.Id == 0 ? null : team.Id, ["name"] = team.Name }, ["players"] = players });
        }

        return result;
    }

    private async Task<JsonArray> InjuriesAsync(JsonObject match, Call call)
    {
        var missing = (await LineupDocAsync(match, call))?["unavailable_players"] as JsonObject;
        var result = new JsonArray();
        foreach (var side in (string[])["home", "away"])
            foreach (var p in missing is null ? [] : Players(missing, side))
            {
                var status = Text(p, "status") ?? "";
                var reason = Text(p, "reason");
                // Ceza gerekçesi "suspended" geçmeden de gelebilir ("5 yellow cards"); durum sakatlık sanılmasın.
                if (status == "suspended" && reason?.Contains("yellow", StringComparison.OrdinalIgnoreCase) != true && reason?.Contains("red card", StringComparison.OrdinalIgnoreCase) != true)
                    reason = "Suspended";

                var team = Side(match, side);
                result.Add(new JsonObject
                {
                    ["player"] = new JsonObject
                    {
                        ["id"] = PlayerId(p),
                        ["name"] = Text(p, "name"),
                        ["type"] = status == "doubtful" ? "Questionable" : "Missing Fixture",
                        ["reason"] = reason
                    },
                    ["team"] = new JsonObject { ["id"] = team.Id == 0 ? null : team.Id, ["name"] = team.Name }
                });
            }

        return result;
    }

    /*
     * Ücretsiz planda tek fiyat gelir: şirketlerin ortalaması (consensus). Kaç şirketten hesaplandığı bu cevapta olmadığı için tek "bookmaker" olarak yazılır.
     */
    private async Task<JsonArray> OddsAsync(JsonObject match, Call call)
    {
        var doc = await api.GetAsync($"events/{Int(match, "id")}/odds/", ShortTtl, call.Token);
        if (doc?["odds"] is not JsonObject odds)
            return [];

        var bets = new JsonArray();
        void Bet(int id, params (string Label, string Field)[] values)
        {
            var prices = values.Select(v => (v.Label, Odd: Number(odds, v.Field))).ToList();
            if (prices.All(p => p.Odd is > 1))
                bets.Add(new JsonObject
                {
                    ["id"] = id,
                    ["values"] = new JsonArray(prices.Select(p =>
                        (JsonNode?)new JsonObject { ["value"] = p.Label, ["odd"] = p.Odd!.Value.ToString("0.00##", CultureInfo.InvariantCulture) }).ToArray())
                });
        }

        Bet(1, ("Home", "home_win"), ("Draw", "draw"), ("Away", "away_win"));
        Bet(5, ("Over 2.5", "over_25_goals"), ("Under 2.5", "under_25_goals"));
        Bet(8, ("Yes", "btts_yes"), ("No", "btts_no"));
        if (bets.Count == 0)
            return [];

        return
        [
            new JsonObject
            {
                ["update"] = Text(doc, "last_update_at") ?? Text(doc, "last_change_at"),
                ["bookmakers"] = new JsonArray(new JsonObject { ["id"] = 0, ["name"] = "Bzzoiro consensus", ["bets"] = bets })
            }
        ];
    }

    // ---- Takımlar ----

    private async Task<JsonArray?> WithTeamAsync(Call call, Func<int, int, Call, Task<JsonArray?>> read) =>
        call.Int("team") is { } canonical && TeamId(canonical) is { } id ? await read(id, canonical, call) : null;

    private async Task<JsonArray?> SquadAsync(int id, int canonical, Call call)
    {
        var doc = await api.GetAsync($"teams/{id}/squad/", ShortTtl, call.Token);
        // Bazı kulüpler altyapıyı da kaydeder: forma numarası olmayan ve bir yıldır oynamamış oyuncu alınmaz.
        var players = Players(doc ?? [], "players").Where(p => Int(p, "jersey_number") is not null || Int(p, "apps_365d") is > 0).Select(p => (JsonNode?)new JsonObject
        {
            ["id"] = PlayerId(p),
            ["name"] = Text(p, "name"),
            ["number"] = Int(p, "jersey_number"),
            ["position"] = Position(p) switch { "G" => "Goalkeeper", "D" => "Defender", "M" => "Midfielder", "F" => "Attacker", _ => null },
            ["photo"] = PlayerId(p) is { } player ? FootballIds.PlayerPhoto(player) : null
        });

        return [new JsonObject { ["team"] = new JsonObject { ["id"] = canonical }, ["players"] = new JsonArray(players.ToArray()) }];
    }

    // Yalnızca şu anki teknik direktör bilinir; ayrılanlar listesi boş kalır.
    private async Task<JsonArray?> CoachAsync(int id, int canonical, Call call)
    {
        var coach = (await api.GetAsync($"teams/{id}/", ShortTtl, call.Token))?["coach"] as JsonObject;
        if (Text(coach, "name") is not { } name)
            return [];

        return
        [
            new JsonObject
            {
                ["name"] = name,
                ["career"] = new JsonArray(new JsonObject
                {
                    ["team"] = new JsonObject { ["id"] = canonical },
                    ["start"] = Text(coach, "since") is { Length: >= 10 } since ? since[..10] : null,
                    ["end"] = null
                })
            }
        ];
    }

    /*
     * Oyuncuların sezon toplamı. Bzzoiro'da sezon lige bağlıdır: takımın o sezon en çok maç yaptığı lig alınır, kupalar ayrı gelir ve sayılmaz.
     * İlk 11'de başlama sayısı verilmez; dakikadan yaklaşık hesaplanır (90 dakika = bir maç).
     */
    private async Task<JsonArray?> PlayerSeasonAsync(int id, int canonical, Call call)
    {
        if (call.Int("season") is not { } season)
            return null;

        if (call.Int("page") is > 1)
            return [];

        var events = await api.GetAllAsync($"teams/{id}/fixtures/?date_from={season}-07-01&date_to={season + 1}-06-30", DayTtl, 1, call.Token);
        var leagues = await LeaguesAsync(call.Token);
        int? seasonId = null;
        foreach (var group in events.Where(e => Int(e, "season_id") is not null).GroupBy(e => Int(e, "season_id")).OrderByDescending(g => g.Count(e => Text(e, "stage") == "regular-season")).ThenByDescending(g => g.Count()))
            if (await SeasonYearAsync(group.First(), leagues, call.Token) == season)
            {
                seasonId = group.Key;
                break;
            }

        if (seasonId is null)
            return [];

        var doc = await api.GetAsync($"teams/{id}/player-stats/?season_id={seasonId}", ShortTtl, call.Token);

        return new JsonArray(Players(doc ?? [], "players").Where(p => p["player"] is JsonObject).Select(p =>
        {
            var (matches, minutes) = (Int(p, "matches") ?? 0, Int(p, "minutes") ?? 0);

            return (JsonNode?)new JsonObject
            {
                ["player"] = new JsonObject { ["id"] = PlayerId((JsonObject)p["player"]!), ["name"] = Text(p["player"], "name") },
                ["statistics"] = new JsonArray(new JsonObject
                {
                    ["team"] = new JsonObject { ["id"] = canonical },
                    ["games"] = new JsonObject
                    {
                        ["appearences"] = matches,
                        ["lineups"] = Math.Min(matches, (int)Math.Round(minutes / 90.0)),
                        ["minutes"] = minutes,
                        ["rating"] = Number(p, "avg_rating")?.ToString("0.00", CultureInfo.InvariantCulture)
                    },
                    ["goals"] = new JsonObject { ["total"] = Int(p, "goals"), ["assists"] = Int(p, "goal_assist") },
                    ["tackles"] = new JsonObject { ["total"] = Int(p, "total_tackle"), ["interceptions"] = Int(p, "interception") },
                    ["dribbles"] = new JsonObject { ["success"] = Int(p, "won_contest") },
                    ["penalty"] = new JsonObject { ["missed"] = Int(p, "penalty_miss") }
                })
            };
        }).ToArray());
    }

    // ---- Lig ve sezon ----

    private async Task<JsonArray?> StandingsAsync(Call call)
    {
        if (call.Int("league") is not { } league || call.Int("season") is not { } season || await LeagueIdAsync(league, call.Token) is not { } id
            || await SeasonIdAsync(id, season, call.Token) is not { } seasonId)

            return null;

        var doc = await api.GetAsync($"leagues/{id}/standings/?season_id={seasonId}", ShortTtl, call.Token);
        var tables = new JsonArray();
        if (doc?["groups"] is JsonObject { Count: > 0 } groups)
            foreach (var (name, rows) in groups)
                tables.Add(Table(rows, name));
        else if (doc?["standings"] is JsonArray { Count: > 0 } rows)
            tables.Add(Table(rows, null));

        var info = LeagueOf(id, await LeaguesAsync(call.Token));

        return tables.Count == 0 ? [] : [new JsonObject { ["league"] = new JsonObject { ["id"] = league, ["name"] = info.Name, ["standings"] = tables } }];
    }

    private JsonArray Table(JsonNode? rows, string? group) => new((rows as JsonArray ?? []).OfType<JsonObject>().Select(r =>
    {
        var team = Team(Int(r, "team_id"), Text(r, "team_name") ?? "");

        return (JsonNode?)new JsonObject
        {
            ["rank"] = Int(r, "position"),
            ["team"] = TeamNode(team),
            ["points"] = Int(r, "pts"),
            ["goalsDiff"] = Int(r, "gd"),
            ["group"] = group,
            ["form"] = Text(r, "form"),
            ["description"] = Zone(r["zone"]),
            ["all"] = new JsonObject
            {
                ["played"] = Int(r, "played"),
                ["win"] = Int(r, "won"),
                ["draw"] = Int(r, "drawn"),
                ["lose"] = Int(r, "lost"),
                ["goals"] = new JsonObject { ["for"] = Int(r, "gf"), ["against"] = Int(r, "ga") }
            }
        };
    }).ToArray());

    /// <summary>
    /// Puan tablosu bölgesi, API-Football ifadesiyle; bölge rengi ve maçın önemi bu ifadeden okunur.
    /// </summary>
    /// <param name="zone">Bzzoiro bölgesi.</param>
    /// <returns>Açıklama; bölge yoksa null.</returns>
    public static string? Zone(JsonNode? zone) => (Text(zone, "key"), Text(zone, "type")) switch
    {
        ("cl" or "clq", _) => "Promotion - Champions League",
        ("el" or "elq", _) => "Promotion - Europa League",
        ("uecl" or "ueclq", _) => "Promotion - Conference League",
        (_, "relegation") => "Relegation",
        (_, "promotion") => "Promotion",
        (_, "playoff") => "Promotion - Play-off",
        _ => Text(zone, "label")
    };

    private async Task<IReadOnlyDictionary<int, JsonObject>> LeaguesAsync(CancellationToken cancellationToken) =>
        (await api.GetAllAsync("leagues/?include_inactive=true", DayTtl, MaxPages, cancellationToken))
        .Where(l => Int(l, "id") is not null).DistinctBy(l => Int(l, "id")).ToDictionary(l => Int(l, "id")!.Value);

    private (int? Id, string Name, string Country) LeagueOf(int? id, IReadOnlyDictionary<int, JsonObject> leagues)
    {
        if (id is not { } n)
            return (null, "", "World");

        if (links.ByBzzoiro(FootballLinkKind.League, n) is { ApiFootballId: { } linked } link)
            return (linked, link.Name, link.Country ?? "World");

        var league = leagues.GetValueOrDefault(n);
        var (name, country) = (Text(league, "name") ?? "", KnownLeagues.Country(Text(league, "country")));
        var women = league?["is_women"] is JsonValue w && w.TryGetValue(out bool isWomen) && isWomen;
        if (!women && KnownLeagues.Find(name, country) is { } known && links.ByApiFootball(FootballLinkKind.League, known.Id) is null)
            return (known.Id, known.Name, known.Country);

        return (FootballIds.Offset + n, women && !name.Contains("Women", StringComparison.OrdinalIgnoreCase) ? $"{name} Women" : name, country);
    }

    private async Task<int?> LeagueIdAsync(int canonical, CancellationToken cancellationToken)
    {
        if (FootballIds.IsBzzoiro(canonical))
            return canonical - FootballIds.Offset;

        if (links.ByApiFootball(FootballLinkKind.League, canonical) is { } link)
            return link.BzzoiroId;

        var leagues = await LeaguesAsync(cancellationToken);

        return KnownLeagues.ById(canonical) is null ? null : leagues.Keys.Where(id => LeagueOf(id, leagues).Id == canonical).Select(id => (int?)id).FirstOrDefault();
    }

    private Task<JsonObject?> SeasonsAsync(int leagueId, CancellationToken cancellationToken) => api.GetAsync($"leagues/{leagueId}/seasons/", DayTtl, cancellationToken);

    private static int? Year(JsonNode? season) =>
        Int(season, "year") ?? (Text(season, "start_date") is { Length: >= 4 } start && int.TryParse(start[..4], out var year) ? year : null);

    private async Task<int?> SeasonIdAsync(int leagueId, int year, CancellationToken cancellationToken) =>
        ((await SeasonsAsync(leagueId, cancellationToken))?["seasons"] as JsonArray ?? []).FirstOrDefault(s => Year(s) == year) is { } season ? Int(season, "id") : null;

    private async Task<int?> SeasonYearAsync(JsonObject e, IReadOnlyDictionary<int, JsonObject> leagues, CancellationToken cancellationToken)
    {
        if (Int(e, "season_id") is not { } seasonId || Int(e, "league_id") is not { } leagueId)
            return null;

        var current = leagues.GetValueOrDefault(leagueId)?["current_season"];
        if (Int(current, "id") == seasonId)
            return Year(current);

        return Year(((await SeasonsAsync(leagueId, cancellationToken))?["seasons"] as JsonArray ?? []).FirstOrDefault(s => Int(s, "id") == seasonId));
    }

    // ---- Numara eşleme ----

    /*
     * İlk kez görülen maçlara uygulama numarası verir. Adaylar: kayıtlı tahminler ve API-Football'un aynı sorguya cevabı (o maçlar için bir kez).
     * API-Football'a ulaşılamıyorsa (abonelik bitti, kota doldu) kalan maçlar kendi numarasını alır; bir saat boyunca yeniden sorulmaz.
     */
    private async Task LinkAsync(IReadOnlyCollection<JsonObject> events, IReadOnlyList<string> apiFootballPaths, Call call)
    {
        List<JsonObject> New() => events.Where(e => Int(e, "id") is { } id && links.ByBzzoiro(FootballLinkKind.Fixture, id) is null
                                                    && Text(e, "home_team") is not null && Text(e, "away_team") is not null).DistinctBy(e => Int(e, "id")).ToList();
        if (New().Count == 0)
            return;

        await _linkGate.WaitAsync(call.Token);
        try
        {
            var unknown = New();
            if (unknown.Count == 0)
                return;

            var fixtures = unknown.Select(Fixture).ToList();
            var candidates = new List<SourceFixture>();
            foreach (var path in apiFootballPaths)
                candidates.AddRange((await ReadApiFootballAsync(path, call) ?? []).OfType<JsonObject>().Select(ApiFixture).OfType<SourceFixture>());

            var stored = await links.StoredMatchesAsync(fixtures.Min(f => f.Kickoff).AddHours(-14), fixtures.Max(f => f.Kickoff).AddHours(14), call.Token);
            candidates.AddRange(stored.Where(s => candidates.All(c => c.Id != s.Id)));
            var free = candidates.Where(c => links.ByApiFootball(FootballLinkKind.Fixture, c.Id) is null).DistinctBy(c => c.Id).ToList();
            var pairs = FixtureMatcher.Match(fixtures, free, id => links.ByBzzoiro(FootballLinkKind.Team, id)?.ApiFootballId);

            var rows = LearnedLinks(pairs);
            var matched = pairs.ToDictionary(p => p.Left.Id, p => p.Right.Id);
            rows.AddRange(fixtures.Select(f => Row(FootballLinkKind.Fixture, f.Id, matched.TryGetValue(f.Id, out var api) ? api : null, f.Home, null, f.Away, f.Kickoff)));
            await links.SaveAsync(rows, call.Token);
            logger.LogInformation("Football links: {Matched} of {Count} new fixtures matched with API-Football.", matched.Count, fixtures.Count);
        }
        finally
        {
            _linkGate.Release();
        }
    }

    // Eşleşen maçların takımları ve ligi de karşılıklıdır. Lig için maçların çoğunluğu aynı ligi göstermeli.
    private List<FootballLink> LearnedLinks(List<(SourceFixture Left, SourceFixture Right)> pairs)
    {
        var rows = new List<FootballLink>();
        var teams = pairs.SelectMany(p => new[] { (Left: p.Left.HomeId, Right: p.Right.HomeId, Name: p.Right.Home), (Left: p.Left.AwayId, Right: p.Right.AwayId, Name: p.Right.Away) });
        foreach (var t in teams.Where(t => t is { Left: not null, Right: not null }).DistinctBy(t => t.Left))
            if (links.ByBzzoiro(FootballLinkKind.Team, t.Left!.Value) is null)
                rows.Add(Row(FootballLinkKind.Team, t.Left.Value, t.Right, t.Name));

        foreach (var group in pairs.Where(p => p.Left.LeagueId is not null && p.Right.LeagueId is not null).GroupBy(p => p.Left.LeagueId!.Value))
        {
            var top = group.GroupBy(p => p.Right.LeagueId!.Value).MaxBy(g => g.Count())!;
            if (links.ByBzzoiro(FootballLinkKind.League, group.Key) is null && top.Count() * 3 >= group.Count() * 2)
                rows.Add(Row(FootballLinkKind.League, group.Key, top.Key, top.First().Right.League ?? "", top.First().Right.Country));
        }

        return rows;
    }

    private FootballLink Row(FootballLinkKind kind, int id, int? apiFootballId, string name, string? country = null, string? away = null, DateTimeOffset? kickoff = null) => new()
    {
        Kind = kind,
        BzzoiroId = id,
        ApiFootballId = apiFootballId,
        CanonicalId = apiFootballId ?? FootballIds.Offset + id,
        Name = Cut(name),
        AwayName = away is null ? null : Cut(away),
        Country = country,
        Kickoff = kickoff is { } k ? FootballLinks.Local(k) : null,
        CreatedAt = FootballLinks.Local(clock.GetUtcNow())
    };

    private static string Cut(string text) => text.Length <= 150 ? text : text[..150];

    private async Task<JsonArray?> ReadApiFootballAsync(string path, Call call)
    {
        if (_apiFootballPausedUntil > clock.GetUtcNow())
            return null;

        var response = (await call.ApiFootball(path, call.Token))?["response"] as JsonArray;
        if (response is null)
            _apiFootballPausedUntil = clock.GetUtcNow() + LookupPause;

        return response;
    }

    /// <summary>
    /// API-Football "fixtures" öğesinden eşleştirme bilgisi.
    /// </summary>
    /// <param name="item">response[] öğesi.</param>
    /// <returns>Maç; zorunlu alanı eksikse null.</returns>
    public static SourceFixture? ApiFixture(JsonObject item) =>
        Int(item["fixture"], "id") is { } id && DateTimeOffset.TryParse(Text(item["fixture"], "date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var kickoff)
        && Text(item["teams"]?["home"], "name") is { } home && Text(item["teams"]?["away"], "name") is { } away
            ? new SourceFixture(id, kickoff, Int(item["teams"]?["home"], "id"), home, Int(item["teams"]?["away"], "id"), away, Int(item["league"], "id"),
                Text(item["league"], "name"), Text(item["league"], "country"))
            : null;

    // ---- Yardımcılar ----

    private static DateTimeOffset Kickoff(JsonObject e) =>
        DateTimeOffset.TryParse(Text(e, "event_date"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : DateTimeOffset.MinValue;

    private static DateOnly LocalDate(JsonObject e, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Kickoff(e), zone).DateTime);

    private static string? Text(JsonNode? node, string name) =>
        node is JsonObject o && o[name] is JsonValue v && v.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static double? Number(JsonNode? node, string name) => node is JsonObject o && o[name] is JsonValue v && v.TryGetValue(out double number) ? number : null;

    private static int? Int(JsonNode? node, string name) => Number(node, name) is { } number ? (int)Math.Round(number) : null;

    private static Task EachAsync<T>(IEnumerable<T> items, Func<T, Task> action, CancellationToken cancellationToken) =>
        System.Threading.Tasks.Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = cancellationToken }, async (item, _) => await action(item));
}
