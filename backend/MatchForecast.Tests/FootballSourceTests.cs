using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Security;
using MatchForecast.Data.Seed;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.FootballSource;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatchForecast.Tests;

/*
 * Futbol veri kaynağı seçimi: Bzzoiro cevabının API-Football biçimine çevrilmesi, numara eşleme, yedeğe düşme ve geri dönüş.
 * Bzzoiro örnekleri OpenAPI şemasına göre elle yazıldı; gerçek cevap değildir.
 */
public partial class FootballSourceTests
{
    private static readonly DateOnly Today = IstanbulTime.Today;
    private static readonly DateTimeOffset Kickoff = new DateTimeOffset(Today.ToDateTime(new TimeOnly(20, 0)), TimeSpan.FromHours(3)).ToUniversalTime();

    // İki API'nin yerine geçer: yol => cevap; tanımsız yol 404.
    internal sealed class FakeApi : HttpMessageHandler
    {
        private readonly List<(string Prefix, HttpStatusCode Status, string Body)> _routes = [];
        public List<string> Requests { get; } = [];

        public FakeApi On(string prefix, string body, HttpStatusCode status = HttpStatusCode.OK)
        {
            _routes.Insert(0, (prefix, status, body));

            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            lock (Requests)
                Requests.Add(path);

            var route = _routes.FirstOrDefault(r => path.StartsWith(r.Prefix, StringComparison.Ordinal));

            var response = new HttpResponseMessage(route.Prefix is null ? HttpStatusCode.NotFound : route.Status)
            {
                Content = new StringContent(route.Body ?? "{}", Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation("RateLimit-Policy", "\"football\";q=7500;w=86400");
            response.Headers.TryAddWithoutValidation("RateLimit", "\"football\";r=7213;t=52800");

            return Task.FromResult(response);
        }
    }

    private sealed class Harness
    {
        public FakeApi Api { get; } = new();
        public FakeApi Bzzoiro { get; } = new();
        public FootballSources Sources { get; }
        public FootballLinks Links { get; }
        public ServiceProvider Services { get; }
        public ApiFootballOddsProvider Provider { get; }
        private readonly HttpClient _http;

        private sealed class Factory(HttpMessageHandler handler, Uri? baseAddress = null) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(handler, false) { BaseAddress = baseAddress };
        }

        public GapMatches Gaps { get; }
        public GapMatchUpdater Updater { get; }

        public Harness(FootballSourceName source = FootballSourceName.Bzzoiro, TimeProvider? time = null)
        {
            var clock = time ?? TimeProvider.System;
            var options = Microsoft.Extensions.Options.Options.Create(new OddsProviderOptions { ApiKey = "af-key" });
            var database = Guid.NewGuid().ToString();
            Services = new ServiceCollection().AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(database)).BuildServiceProvider();
            Sources = new FootballSources(options);
            Use(source);
            var cache = new InMemoryRedisCacheService();
            Links = new FootballLinks(Services.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<FootballLinks>.Instance);
            var client = new BzzoiroClient(new Factory(Bzzoiro), cache, Sources, options, clock);
            var football = new BzzoiroFootball(client, Links, clock, NullLogger<BzzoiroFootball>.Instance);
            Gaps = new GapMatches(cache);
            Updater = new GapMatchUpdater(Gaps, Sources, football, Links, new Factory(Api, new Uri(options.Value.BaseUrl)), cache, clock, NullLogger<GapMatchUpdater>.Instance);
            _http = new HttpClient(new FootballSourceHandler(Sources, football, Links, Gaps, NullLogger<FootballSourceHandler>.Instance) { InnerHandler = Api })
            {
                BaseAddress = new Uri(options.Value.BaseUrl)
            };
            Provider = new ApiFootballOddsProvider(_http, new InMemoryRedisCacheService(), options, NullLogger<ApiFootballOddsProvider>.Instance);
            Api.On("/", """{"errors":[],"response":[]}""");
            Bzzoiro.On("/api/v2/leagues/?", List(new JsonObject
            {
                ["id"] = 52, ["name"] = "Trendyol Super Lig", ["country"] = "Turkey", ["is_women"] = false,
                ["current_season"] = new JsonObject { ["id"] = 900, ["year"] = 2026 }
            }));
        }

        public void Use(FootballSourceName source) => Sources.Set(new FootballSourceSelection(source, source, source), "test-key");

        public async Task<JsonObject> GetAsync(string path) => JsonNode.Parse(await _http.GetStringAsync(path))!.AsObject();
    }

    private static string List(params JsonNode[] items) => new JsonObject { ["count"] = items.Length, ["next"] = null, ["results"] = new JsonArray(items) }.ToJsonString();

    private static JsonObject Event(int id, string home, string away, int homeId, int awayId, DateTimeOffset? kickoff = null, string status = "upcoming") => new()
    {
        ["id"] = id, ["league_id"] = 52, ["season_id"] = 900, ["home_team_id"] = homeId, ["home_team"] = home, ["away_team_id"] = awayId, ["away_team"] = away,
        ["event_date"] = (kickoff ?? Kickoff).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), ["status"] = status, ["stage"] = "regular-season", ["round_number"] = 17,
        ["home_score"] = status == "upcoming" ? null : 2, ["away_score"] = status == "upcoming" ? null : 1
    };

    private static string ApiFixtures(params (int Id, int HomeId, string Home, int AwayId, string Away)[] fixtures) => new JsonObject
    {
        ["errors"] = new JsonArray(),
        ["response"] = new JsonArray(fixtures.Select(f => (JsonNode?)new JsonObject
        {
            ["fixture"] = new JsonObject { ["id"] = f.Id, ["date"] = Kickoff.ToString("yyyy-MM-dd'T'HH:mm:sszzz"), ["status"] = new JsonObject { ["short"] = "NS" } },
            ["league"] = new JsonObject { ["id"] = 203, ["name"] = "Süper Lig", ["country"] = "Turkey", ["season"] = 2026 },
            ["teams"] = new JsonObject { ["home"] = new JsonObject { ["id"] = f.HomeId, ["name"] = f.Home }, ["away"] = new JsonObject { ["id"] = f.AwayId, ["name"] = f.Away } },
            ["goals"] = new JsonObject()
        }).ToArray())
    }.ToJsonString();

    // Bir maç iki kaynakta da var (API-Football 1001), diğeri yalnızca Bzzoiro'da.
    private static Harness TwoMatches(string status = "upcoming")
    {
        var h = new Harness();
        h.Bzzoiro.On("/api/v2/events/?date_from", List(Event(1, "Galatasaray SK", "Caykur Rizespor", 11, 12, status: status), Event(2, "Amedspor", "Bodrum FK", 13, 14)));
        h.Api.On("/fixtures?date=", ApiFixtures((1001, 645, "Galatasaray", 1007, "Rizespor")));

        return h;
    }

    [Fact]
    public async Task ApiFootballSelected_RequestPassesUntouched()
    {
        var h = new Harness(FootballSourceName.ApiFootball);
        h.Api.On("/fixtures?date=", ApiFixtures((1001, 645, "Galatasaray", 1007, "Rizespor")));

        var match = Assert.Single(await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None));

        Assert.Equal(1001, match.Id);
        Assert.Empty(h.Bzzoiro.Requests);
    }

    [Fact]
    public async Task MissingKey_KeepsApiFootball()
    {
        var h = new Harness();
        h.Sources.Set(h.Sources.Selection, "");

        await h.GetAsync("fixtures?date=2026-01-01");

        Assert.Empty(h.Bzzoiro.Requests);
    }

    [Fact]
    public async Task Day_MatchedFixtureKeepsApiFootballIdentity_NewOneGetsOwnId()
    {
        var h = TwoMatches();

        var matches = await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None);

        var known = matches.Single(m => m.Id == 1001);
        Assert.Equal(("Galatasaray", "Rizespor", 645, 1007), (known.HomeTeam, known.AwayTeam, known.HomeTeamId, known.AwayTeamId));
        Assert.Equal(("Süper Lig", "Turkey", "NS", Kickoff), (known.League, known.Country, known.Status, known.Kickoff.ToUniversalTime()));
        var born = matches.Single(m => m.Id != 1001);
        Assert.Equal((FootballIds.Offset + 2, FootballIds.Offset + 13), (born.Id, born.HomeTeamId));
        // Eşleme veritabanında kalır ve aynı gün API-Football'a yeniden sorulmaz.
        await h.GetAsync($"fixtures?date={Today:yyyy-MM-dd}&timezone=Europe%2FIstanbul");
        Assert.Single(h.Api.Requests);
        using var scope = h.Services.CreateScope();
        Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<AppDbContext>().FootballLinks.CountAsync(x => x.Kind == FootballLinkKind.Fixture));
    }

    [Fact]
    public async Task Day_ApiFootballClosed_MatchesStoredForecastAndKnownLeague()
    {
        var h = TwoMatches();
        h.Api.On("/fixtures?date=", """{"errors":{"access":"suspended"},"response":[]}""");
        using (var scope = h.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Forecasts.Add(new ForecastRecord
            {
                FixtureId = 1001, Kickoff = IstanbulTime.FromLocal(Today.ToDateTime(new TimeOnly(20, 0))).DateTime, HomeTeam = "Galatasaray", AwayTeam = "Rizespor",
                League = "Süper Lig", Country = "Turkey", ResultJson = "{}", AiModel = "test"
            });
            await db.SaveChangesAsync();
        }

        var match = (await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None)).Single(m => m.Id == 1001);

        Assert.Equal(("Süper Lig", "Turkey"), (match.League, match.Country));
    }

    [Fact]
    public async Task Day_OnlyLocalDayIsReturned()
    {
        var h = new Harness();
        // UTC'ye göre önceki gün, İstanbul'a göre bugün 00:30; ikincisi dünün maçı.
        var midnight = new DateTimeOffset(Today.ToDateTime(new TimeOnly(0, 30)), TimeSpan.FromHours(3));
        h.Bzzoiro.On("/api/v2/events/?date_from", List(Event(1, "A Takimi", "B Takimi", 11, 12, midnight), Event(2, "C Takimi", "D Takimi", 13, 14, midnight.AddHours(-1))));

        Assert.Equal(FootballIds.Offset + 1, Assert.Single(await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None)).Id);
    }

    private static string Lineups(string status) => new JsonObject
    {
        ["lineup_status"] = status,
        ["lineups"] = new JsonObject
        {
            ["home"] = new JsonObject
            {
                ["formation"] = "4-3-3",
                ["players"] = new JsonArray(new[] { ("Forvet", "F", 9), ("Kaleci", "G", 1), ("Stoper", "D", 4) }
                    .Concat(Enumerable.Range(1, 8).Select(n => ($"Orta {n}", "M", 10 + n))).Select((p, i) =>
                    (JsonNode?)new JsonObject { ["id"] = 70 + i, ["name"] = p.Item1, ["position"] = p.Item2, ["jersey_number"] = p.Item3 }).ToArray()),
                ["substitutes"] = new JsonArray()
            },
            ["away"] = new JsonObject { ["formation"] = "4-4-2", ["players"] = new JsonArray(new JsonObject { ["id"] = 80, ["name"] = "Deplasman", ["position"] = "G" }), ["substitutes"] = new JsonArray() }
        },
        ["unavailable_players"] = new JsonObject
        {
            ["home"] = new JsonArray(new JsonObject { ["id"] = 75, ["name"] = "Cezalı", ["status"] = "suspended", ["reason"] = "Red" },
                new JsonObject { ["id"] = 76, ["name"] = "Şüpheli", ["status"] = "doubtful", ["reason"] = "Knock" }),
            ["away"] = new JsonArray()
        }
    }.ToJsonString();

    [Fact]
    public async Task Lineups_OnlyConfirmed_SortedFromGoalkeeper()
    {
        var h = TwoMatches();
        h.Bzzoiro.On("/api/v2/events/1/lineups/", Lineups("confirmed"));
        await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None);

        var lineups = await h.Provider.GetLineupsAsync(1001, CancellationToken.None);

        Assert.Equal("Galatasaray", Assert.Single(lineups).Team); // Deplasman kadrosu eksik: 11 oyuncu yoksa alınmaz.
        var body = await h.GetAsync("fixtures/lineups?fixture=1001");
        var names = body["response"]![0]!["startXI"]!.AsArray().Select(p => (string)p!["player"]!["name"]!);
        Assert.Equal(["Kaleci", "Stoper", "Orta 1"], names.Take(3));
        Assert.Equal("Forvet", names.Last());
        Assert.Equal(FootballIds.Offset + 71, (int)body["response"]![0]!["startXI"]![0]!["player"]!["id"]!);

        var predicted = TwoMatches();
        predicted.Bzzoiro.On("/api/v2/events/1/lineups/", Lineups("predicted"));
        await predicted.Provider.GetDayFixturesAsync(Today, CancellationToken.None);
        Assert.Empty(await predicted.Provider.GetLineupsAsync(1001, CancellationToken.None));
    }

    [Fact]
    public async Task Injuries_SuspensionAndDoubtAreRecognised()
    {
        var h = TwoMatches();
        h.Bzzoiro.On("/api/v2/events/1/lineups/", Lineups("confirmed"));
        await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None);

        var rows = (await h.GetAsync("injuries?fixture=1001"))["response"]!.AsArray();

        Assert.Equal(["Suspended/Missing Fixture", "Knock/Questionable"], rows.Select(r => $"{r!["player"]!["reason"]}/{r["player"]!["type"]}"));
    }

    [Fact]
    public async Task Events_AreMappedToApiFootballTypes()
    {
        var h = TwoMatches("finished");
        h.Bzzoiro.On("/api/v2/events/1/commentary/", """
            {"commentary":[
              {"type":"period_start","minute":0,"team":null},
              {"type":"penalty_goal","minute":45,"added_time":2,"team":"home","player":{"id":71,"name":"Icardi"},"text":"Goal"},
              {"type":"own_goal","minute":50,"team":"away","player":{"id":72,"name":"Stoper"},"text":"Own goal"},
              {"type":"substitution","minute":60,"team":"home","player":{"id":71,"name":"Icardi"},"related_player":{"id":73,"name":"Osimhen"},"text":""},
              {"type":"second_yellow_card","minute":80,"team":"away","player":{"id":80,"name":"Rakip"},"text":""},
              {"type":"var","minute":82,"team":"home","player":null,"text":"VAR: goal disallowed for offside"},
              {"type":"corner","minute":85,"team":"home"}]}
            """);
        await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None);

        var rows = (await h.GetAsync("fixtures/events?fixture=1001"))["response"]!.AsArray();

        Assert.Equal(["Goal/Penalty", "Goal/Own Goal", "subst/Substitution", "Card/Second Yellow card", "Var/Goal cancelled"], rows.Select(r => $"{r!["type"]}/{r["detail"]}"));
        Assert.Equal((45, 2, 645), ((int)rows[0]!["time"]!["elapsed"]!, (int)rows[0]!["time"]!["extra"]!, (int)rows[0]!["team"]!["id"]!));
        Assert.Equal(("Icardi", "Osimhen"), ((string)rows[2]!["player"]!["name"]!, (string)rows[2]!["assist"]!["name"]!));
        var match = (await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None)).Single(m => m.Id == 1001);
        Assert.Equal(5, (await h.Provider.GetEventsAsync(match, CancellationToken.None)).Count);
    }

    [Fact]
    public async Task Statistics_AreReadByProvider()
    {
        var h = TwoMatches("finished");
        h.Bzzoiro.On("/api/v2/events/1/stats/", """
            {"stats":{"home":{"ball_possession":61,"total_shots":15,"shots_on_target":7,"corner_kicks":6,"yellow_cards":1,"red_cards":0,"fouls":9,"offsides":2,"xg":{"actual":1.84}},
                      "away":{"ball_possession":39,"total_shots":8,"shots_on_target":2,"corner_kicks":3,"yellow_cards":3,"red_cards":1,"fouls":14,"offsides":1,"xg":{"actual":0.62}}}}
            """);
        var match = (await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None)).Single(m => m.Id == 1001);

        Assert.NotNull(await h.Provider.GetStatisticsAsync(match, CancellationToken.None));
        var home = (await h.GetAsync("fixtures/statistics?fixture=1001"))["response"]![0]!["statistics"]!.AsArray().ToDictionary(x => (string)x!["type"]!, x => x!["value"]?.ToString());
        Assert.Equal(("61%", "1.84", "15"), (home["Ball Possession"], home["expected_goals"], home["Total Shots"]));
    }

    [Fact]
    public async Task Odds_ConsensusIsOneSource()
    {
        var h = TwoMatches();
        h.Bzzoiro.On("/api/v2/events/1/odds/", """{"odds":{"home_win":1.45,"draw":4.6,"away_win":6.8,"over_25_goals":1.6,"under_25_goals":2.3,"btts_yes":1.8,"btts_no":null},"last_change_at":"2026-12-30T10:00:00Z"}""");
        await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None);

        var odds = await h.Provider.GetMarketOddsAsync(1001, CancellationToken.None);

        Assert.NotNull(odds);
        Assert.Equal(1, odds.Bookmakers);
        Assert.NotNull(odds.Over25);
        Assert.Null(odds.BttsYes); // Tek tarafı olan pazarın marjı çıkarılamaz.
    }

    [Fact]
    public async Task Standings_UseApiFootballTeamsAndZones()
    {
        var h = TwoMatches();
        h.Bzzoiro.On("/api/v2/leagues/52/seasons/", """{"seasons":[{"id":900,"year":2026}]}""");
        h.Bzzoiro.On("/api/v2/leagues/52/standings/?season_id=900", """
            {"standings":[{"position":1,"team_id":11,"team_name":"Galatasaray SK","played":17,"won":14,"drawn":2,"lost":1,"gf":40,"ga":12,"gd":28,"pts":44,"form":"WWDWW","zone":{"key":"cl","type":"qualification"}},
                          {"position":2,"team_id":12,"team_name":"Caykur Rizespor","played":17,"won":5,"drawn":5,"lost":7,"gf":20,"ga":25,"gd":-5,"pts":20,"form":"LDWLL","zone":null}]}
            """);
        var match = (await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None)).Single(m => m.Id == 1001);

        var standings = await h.Provider.GetStandingsAsync(match, CancellationToken.None);

        Assert.NotNull(standings);
        Assert.Equal(2, standings.Rows.Count);
        var row = (await h.GetAsync("standings?league=203&season=2026"))["response"]![0]!["league"]!["standings"]![0]![0]!;
        Assert.Equal((645, "Promotion - Champions League"), ((int)row["team"]!["id"]!, (string)row["description"]!));
    }

    [Fact]
    public async Task BzzoiroFails_ApiFootballAnswers()
    {
        var h = new Harness();
        h.Bzzoiro.On("/api/v2/events/", "{}", HttpStatusCode.TooManyRequests);
        h.Api.On("/fixtures?date=", ApiFixtures((1001, 645, "Galatasaray", 1007, "Rizespor")));

        Assert.Equal(1001, Assert.Single(await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None)).Id);
    }

    [Fact]
    public async Task BothSourcesFail_ErrorNamesTheSource()
    {
        var h = new Harness();
        h.Bzzoiro.On("/api/v2/events/", "{}", HttpStatusCode.InternalServerError);
        h.Api.On("/fixtures?date=", """{"errors":{"access":"suspended"},"response":[]}""");

        Assert.NotNull((await h.GetAsync($"fixtures?date={Today:yyyy-MM-dd}"))["errors"]!["bzzoiro"]);
        await Assert.ThrowsAsync<ForecastException>(() => h.Provider.GetDayFixturesAsync(Today, CancellationToken.None));
    }

    [Fact]
    public async Task SwitchBack_BornFixtureIsLinkedAndKeepsItsId()
    {
        var h = TwoMatches();
        await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None);
        h.Use(FootballSourceName.ApiFootball);
        // Maç API-Football'da sonradan yayımlandı.
        h.Api.On("/fixtures?date=", ApiFixtures((1001, 645, "Galatasaray", 1007, "Rizespor"), (1002, 646, "Amed", 1008, "Bodrumspor")));
        h.Api.On("/fixtures?date=", ApiFixtures((1001, 645, "Galatasaray", 1007, "Rizespor"), (1002, 646, "Amedspor", 1008, "Bodrum FK")));
        h.Api.On("/fixtures?id=1002", ApiFixtures((1002, 646, "Amedspor", 1008, "Bodrum FK")));

        var day = (await h.GetAsync($"fixtures?date={Today:yyyy-MM-dd}&timezone=Europe%2FIstanbul"))["response"]!.AsArray();
        var single = (await h.GetAsync($"fixtures?id={FootballIds.Offset + 2}"))["response"]!.AsArray();

        Assert.Equal([1001, FootballIds.Offset + 2], day.Select(x => (int)x!["fixture"]!["id"]!));
        Assert.Equal(FootballIds.Offset + 2, (int)single[0]!["fixture"]!["id"]!);
        Assert.Contains(h.Api.Requests, r => r.StartsWith("/fixtures?id=1002"));
    }

    [Fact]
    public async Task SwitchBack_UnknownBornTeam_ReturnsEmptyWithoutRequest()
    {
        var h = TwoMatches();
        await h.Provider.GetDayFixturesAsync(Today, CancellationToken.None);
        h.Use(FootballSourceName.ApiFootball);
        var before = h.Api.Requests.Count;

        Assert.Empty((await h.GetAsync($"players/squads?team={FootballIds.Offset + 13}"))["response"]!.AsArray());
        Assert.Equal(before, h.Api.Requests.Count);
    }

    [Theory]
    [InlineData("""{"status":"live","period":"2nd_half","current_minute":93}""", "2H", 90, 3)]
    [InlineData("""{"status":"live","period":"2nd_half","current_minute":12}""", "2H", 57, null)]
    [InlineData("""{"status":"halftime"}""", "HT", 45, null)]
    [InlineData("""{"status":"finished"}""", "FT", 90, null)]
    [InlineData("""{"status":"finished","extra_time_score":{"home":1,"away":0}}""", "AET", 120, null)]
    [InlineData("""{"status":"finished","extra_time_score":{"home":0,"away":0},"penalty_shootout":{"home":4,"away":2}}""", "PEN", 120, null)]
    [InlineData("""{"status":"postponed"}""", "PST", null, null)]
    [InlineData("""{"status":"delayed"}""", "NS", null, null)]
    public void Status_UsesApiFootballCodes(string json, string code, int? elapsed, int? extra)
    {
        var status = BzzoiroFootball.Status(JsonNode.Parse(json)!.AsObject());

        Assert.Equal((code, elapsed, extra), (status.Short, status.Elapsed, status.Extra));
    }

    [Theory]
    [InlineData("""{"stage":"regular-season","round_number":15}""", "Regular Season - 15")]
    [InlineData("""{"stage":"league-phase","round_number":3}""", "League Stage - 3")]
    [InlineData("""{"stage":"quarterfinals","stage_name":"Quarter-finals","round_number":4}""", "Quarter-finals")]
    public void Round_UsesApiFootballNames(string json, string expected) => Assert.Equal(expected, BzzoiroFootball.Round(JsonNode.Parse(json)!.AsObject()));

    [Theory]
    [InlineData("Galatasaray SK", "Galatasaray", true)]
    [InlineData("Caykur Rizespor", "Rizespor", true)]
    [InlineData("Fenerbahçe", "Fenerbahce", true)]
    [InlineData("Man City", "Manchester City", true)]
    [InlineData("Arsenal Women", "Arsenal", false)]
    [InlineData("Barcelona B", "Barcelona", false)]
    [InlineData("Real Madrid", "Real Sociedad", false)]
    public void TeamNames_AreCompared(string a, string b, bool same) => Assert.Equal(same, FixtureMatcher.Similarity(a, b) >= 0.7);

    [Fact]
    public void AmbiguousFixture_IsNotLinked()
    {
        SourceFixture F(int id, string home, string away) => new(id, Kickoff, null, home, null, away);

        Assert.Empty(FixtureMatcher.Match([F(1, "Dinamo", "Sparta")], [F(10, "Dinamo Kyiv", "Sparta Praha"), F(11, "Dinamo Zagreb", "Sparta Rotterdam")]));
    }
}

// Yönetim uçları ve v2'nin kullandığı iç adres.
public class FootballSourceApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly FootballSourceTests.FakeApi _api = new FootballSourceTests.FakeApi().On("/", """{"errors":[],"response":[]}""");
    private readonly FootballSourceTests.FakeApi _bzzoiro = new FootballSourceTests.FakeApi().On("/", """{"count":0,"next":null,"results":[]}""");

    private WebApplicationFactory<Program> App() => factory.WithTestJwt().WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.PostConfigure<OddsProviderOptions>(o => o.ApiKey = "af-key");
        s.AddSingleton<IAppSettingsCrypto>(new AesGcmAppSettingsCrypto(Convert.ToBase64String(new byte[32])));
        s.ConfigureHttpClientDefaults(c => { });
        s.AddHttpClient(BzzoiroClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _bzzoiro);
        s.AddHttpClient(Infrastructure.DependencyInjection.GatewayHttpClientName).ConfigurePrimaryHttpMessageHandler(() => _api);
        s.AddHttpClient<IOddsProvider, ApiFootballOddsProvider>().ConfigurePrimaryHttpMessageHandler(() => _api);
    }));

    private static UpdateFootballSourceRequest Request(string source, string? key = null) => new(source, source, source, key);

    [Fact]
    public async Task Switch_ThereAndBack_WithoutRestart()
    {
        var app = App();
        var client = app.CreateClientFor(1, [], PermissionKeys.AppSettingsManage);
        var cache = app.Services.GetRequiredService<IRedisCacheService>();
        await cache.SetAsync(CacheKeys.SourceDependent[0] + "x", "old", TimeSpan.FromHours(1));

        var response = await client.PutAsJsonAsync("/api/football-source", Request("Bzzoiro", "bsd-key"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("bsd-key", body);
        Assert.Null(await cache.GetAsync<string>(CacheKeys.SourceDependent[0] + "x"));
        var sources = app.Services.GetRequiredService<FootballSources>();
        Assert.Equal(FootballSourceName.Bzzoiro, sources.Of(FootballDataGroup.Matches));
        using (var scope = app.Services.CreateScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AppSettings.Where(x => x.Key.StartsWith("OddsProvider:")).ToDictionaryAsync(x => x.Key);
            Assert.Equal("Bzzoiro", rows["OddsProvider:Sources:Odds"].Value);
            Assert.True(rows["OddsProvider:Bzzoiro:ApiKey"].IsEncrypted);
            Assert.DoesNotContain("bsd-key", rows["OddsProvider:Bzzoiro:ApiKey"].Value);
        }

        // Yalnızca oranlar Bzzoiro'da kalır; anahtar yeniden istenmez.
        var back = await client.PutAsJsonAsync("/api/football-source", new UpdateFootballSourceRequest("ApiFootball", "ApiFootball", "Bzzoiro"));
        var state = await back.Content.ReadFromJsonAsync<FootballSourceResponse>();
        Assert.Equal(("ApiFootball", "Bzzoiro", true), (state!.Matches, state.Odds, state.HasBzzoiroKey));
        Assert.Equal(FootballSourceName.ApiFootball, sources.Of(FootballDataGroup.Matches));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "bad")]
    [InlineData(HttpStatusCode.OK, null)]
    public async Task RejectedOrMissingKey_ChangesNothing(HttpStatusCode status, string? key)
    {
        _bzzoiro.On("/api/v2/leagues/", "{}", status);
        var app = App();

        var response = await app.CreateClientFor(1, [], PermissionKeys.AppSettingsManage).PutAsJsonAsync("/api/football-source", Request("Bzzoiro", key));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(FootballSourceSelection.AllApiFootball, app.Services.GetRequiredService<FootballSources>().Selection);
    }

    [Fact]
    public async Task Switch_NeedsPermission_AndKnownSource()
    {
        var app = App();

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().GetAsync("/api/football-source")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.CreateClientFor(1, []).GetAsync("/api/football-source")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await app.CreateClientFor(1, [], PermissionKeys.AppSettingsManage).PutAsJsonAsync("/api/football-source", Request("Baska"))).StatusCode);
    }

    [Fact]
    public async Task Usage_ShowsBzzoiroSeparately()
    {
        var app = App();
        _bzzoiro.On("/api/v2/events/7/odds/", "{}", HttpStatusCode.InternalServerError);
        app.Services.GetRequiredService<FootballSources>().Set(FootballSourceSelection.AllApiFootball, "bsd-key");
        var client = app.Services.GetRequiredService<BzzoiroClient>();
        await client.GetAsync("leagues/?limit=1", TimeSpan.Zero, CancellationToken.None);
        await Assert.ThrowsAsync<BzzoiroException>(() => client.GetAsync("events/7/odds/", TimeSpan.Zero, CancellationToken.None));

        // Kayıtlar arka planda toplu yazılır (en çok 5 sn).
        var admin = app.CreateClientFor(1, [], PermissionKeys.AiUsageView);
        AiUsageReportResponse? report = null;
        for (var i = 0; i < 60 && report?.BzzoiroRequests is null; i++)
        {
            await Task.Delay(200);
            report = await admin.GetFromJsonAsync<AiUsageReportResponse>("/api/ai-usage?days=7");
        }

        var used = report!.BzzoiroRequests!;
        Assert.Equal(["events/{id}/odds", "leagues"], used.Endpoints.Select(x => x.Endpoint).Order());
        Assert.True(used.Failures >= 1);
        Assert.Contains(used.Recent, x => x is { Query: "id=7", StatusCode: 500, Remaining: 7213 });
        Assert.Equal((7500, 7213), (report.Bzzoiro!.Limit, report.Bzzoiro.Remaining));
        Assert.Equal(0, report.ApiFootballRequests!.Requests);
    }

    [Fact]
    public async Task Gateway_NeedsSharedKey_AndForwardsPath()
    {
        var app = App();
        var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/internal/football/fixtures?id=1")).StatusCode);

        client.DefaultRequestHeaders.Add("x-apisports-key", "af-key");
        var response = await client.GetAsync("/internal/football/fixtures/lineups?fixture=7");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/fixtures/lineups?fixture=7", _api.Requests);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/internal/football/https://example.test/x")).StatusCode);
    }
}
