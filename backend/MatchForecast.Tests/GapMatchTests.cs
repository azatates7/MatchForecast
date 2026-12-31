using System.Text.Json.Nodes;
using MatchForecast.Infrastructure.FootballSource;

namespace MatchForecast.Tests;

// Bzzoiro'da olmayan seçili takım maçları (GapMatches): 4 Ocak 2027 20.30 Galatasaray - Konyaspor.
public partial class FootballSourceTests
{
    private static readonly DateTimeOffset CupKickoff = new(2027, 1, 4, 20, 30, 0, TimeSpan.FromHours(3));

    private sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    private static JsonObject CupItem(string status, int? elapsed, bool lineups) => new()
    {
        ["fixture"] = new JsonObject { ["id"] = 7001, ["date"] = CupKickoff.ToString("yyyy-MM-dd'T'HH:mm:sszzz"), ["status"] = new JsonObject { ["short"] = status, ["elapsed"] = elapsed } },
        ["league"] = new JsonObject { ["id"] = 551, ["name"] = "Super Cup", ["country"] = "Turkey", ["season"] = 2026 },
        ["teams"] = new JsonObject { ["home"] = new JsonObject { ["id"] = 645, ["name"] = "Galatasaray" }, ["away"] = new JsonObject { ["id"] = 607, ["name"] = "Konyaspor" } },
        ["goals"] = new JsonObject { ["home"] = elapsed is null ? null : 1, ["away"] = elapsed is null ? null : 0 },
        ["lineups"] = lineups ? new JsonArray(new JsonObject { ["formation"] = "4-3-3" }, new JsonObject { ["formation"] = "4-4-2" }) : new JsonArray()
    };

    private static string Body(params JsonNode[] items) => new JsonObject { ["errors"] = new JsonArray(), ["response"] = new JsonArray(items) }.ToJsonString();

    private static (Harness Harness, MovingClock Clock) Cup(DateTimeOffset now)
    {
        var clock = new MovingClock(now);
        var h = new Harness(time: clock);
        h.Bzzoiro.On("/api/v2/events/?date_from", List());
        // Aynı günde takip edilmeyen iki takımın maçı da var; eklenmemeli.
        var other = CupItem("NS", null, false);
        other["fixture"]!["id"] = 7002;
        other["teams"] = new JsonObject { ["home"] = new JsonObject { ["id"] = 1, ["name"] = "Alpha" }, ["away"] = new JsonObject { ["id"] = 2, ["name"] = "Beta" } };
        h.Api.On("/fixtures?date=2027-01-04", Body(CupItem("NS", null, false), other));

        return (h, clock);
    }

    // Dakika dakika ilerler; bu sürede API-Football'a giden istekleri döner.
    private static async Task<List<string>> RunAsync(Harness h, MovingClock clock, DateTimeOffset until)
    {
        h.Api.Requests.Clear();
        while (clock.Now < until)
        {
            await h.Updater.RunAsync(CancellationToken.None);
            clock.Now = clock.Now.AddMinutes(1);
        }

        return [.. h.Api.Requests];
    }

    [Fact]
    public async Task Gap_AsksApiFootball_OnlyAtNight_AtLineupTime_AndEveryFiveMinutesLive()
    {
        var (h, clock) = Cup(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.FromHours(3)));

        Assert.Empty(await RunAsync(h, clock, new(2027, 1, 3, 0, 5, 0, TimeSpan.FromHours(3))));

        // Gece: iki günün listesi birer kez. 4 Ocak'ta maç bulundu, bir daha sorulmaz; 5 Ocak boş, ertesi geceler yine denenir.
        var firstNight = await RunAsync(h, clock, new(2027, 1, 4, 0, 5, 0, TimeSpan.FromHours(3)));
        Assert.Equal(["/fixtures?date=2027-01-04&timezone=Europe/Istanbul", "/fixtures?date=2027-01-05&timezone=Europe/Istanbul"], firstNight);

        var matchNight = await RunAsync(h, clock, CupKickoff.AddMinutes(-50));
        Assert.Equal(["/fixtures?date=2027-01-05&timezone=Europe/Istanbul", "/injuries?fixture=7001", "/odds?fixture=7001"], matchNight.Order());

        // Kadro zamanı: ilk 11 on dakika sonra açıklanıyor, sonra maça kadar istek yok.
        h.Api.On("/fixtures?ids=7001", Body(CupItem("NS", null, false)));
        var waiting = await RunAsync(h, clock, CupKickoff.AddMinutes(-40));
        Assert.Equal(["/fixtures?ids=7001&timezone=Europe/Istanbul", "/odds?fixture=7001", "/fixtures?ids=7001&timezone=Europe/Istanbul"], waiting);
        h.Api.On("/fixtures?ids=7001", Body(CupItem("NS", null, true)));
        Assert.Single(await RunAsync(h, clock, CupKickoff));

        // Canlı: 5 dakikada bir tek istek; bitince durur.
        h.Api.On("/fixtures?ids=7001", Body(CupItem("2H", 61, true)));
        Assert.Equal(12, (await RunAsync(h, clock, CupKickoff.AddMinutes(60))).Count);
        h.Api.On("/fixtures?ids=7001", Body(CupItem("FT", 90, true)));
        Assert.Equal(1, (await RunAsync(h, clock, CupKickoff.AddHours(3))).Count(r => r.Contains("7001")));
    }

    [Fact]
    public async Task Gap_AnswersUserRequests_WithoutApiFootball()
    {
        var (h, clock) = Cup(new DateTimeOffset(2027, 1, 4, 0, 5, 0, TimeSpan.FromHours(3)));
        h.Api.On("/odds?fixture=7001", Body(new JsonObject { ["update"] = "x" }));
        await RunAsync(h, clock, clock.Now.AddMinutes(1));
        h.Api.On("/fixtures?ids=7001", Body(CupItem("2H", 61, true)));
        clock.Now = CupKickoff.AddMinutes(76);
        await RunAsync(h, clock, clock.Now.AddMinutes(1));
        h.Api.Requests.Clear();

        var match = Assert.Single(await h.Provider.GetMatchesAsync(new DateOnly(2027, 1, 4), CancellationToken.None));
        Assert.Equal((7001, "Galatasaray", "2H", 61), (match.Id, match.HomeTeam, match.Status, match.Elapsed!.Value));
        Assert.Equal(7001, (await h.Provider.GetMatchAsync(7001, CancellationToken.None))!.Id);
        Assert.Single((await h.GetAsync("fixtures?ids=7001"))["response"]!.AsArray());
        Assert.Equal(2, (await h.GetAsync("fixtures/lineups?fixture=7001"))["response"]!.AsArray().Count);
        Assert.Single((await h.GetAsync("odds?fixture=7001"))["response"]!.AsArray());
        Assert.Empty((await h.GetAsync("injuries?fixture=7001"))["response"]!.AsArray());
        Assert.Empty(h.Api.Requests);

        // Kupanın puan durumu Bzzoiro'da yok: API-Football'a günde bir kez sorulur.
        await h.GetAsync("standings?league=551&season=2026");
        await h.GetAsync("standings?league=551&season=2026");
        Assert.Single(h.Api.Requests);
    }

    [Fact]
    public async Task Gap_ManualCheck_DoesNotWaitForNight_AndDoesNotRepeatFoundDay()
    {
        var (h, clock) = Cup(new DateTimeOffset(2027, 1, 1, 15, 0, 0, TimeSpan.FromHours(3)));
        h.Api.On("/fixtures?date=2027-01-05", """{"errors":{"requests":"limit"},"response":[]}""");
        Assert.All((await h.Updater.StatusAsync()).Days, d => Assert.Null(d.CheckedAt));

        var first = await h.Updater.CheckNowAsync(CancellationToken.None);
        var match = Assert.Single(first.Days[0].Matches);
        Assert.Equal(("Galatasaray", "Konyaspor", false, false), (match.HomeTeam, match.AwayTeam, match.HasOdds, match.HasLineups));
        Assert.Equal((false, true), (first.Days[0].Failed, first.Days[1].Failed));

        // Bulunan gün sorulmaz; cevap alınamayan gün bekleme süresi dolmadan da elle denenebilir.
        h.Api.On("/fixtures?date=2027-01-05", Body());
        h.Api.Requests.Clear();
        clock.Now = clock.Now.AddMinutes(1);
        var second = await h.Updater.CheckNowAsync(CancellationToken.None);
        Assert.Equal(["/fixtures?date=2027-01-05&timezone=Europe/Istanbul"], h.Api.Requests);
        Assert.False(second.Days[1].Failed);
        Assert.NotNull(second.Days[1].CheckedAt);
    }

    [Fact]
    public async Task Gap_Stops_WhenBzzoiroHasTheMatch_OrSourceIsApiFootball()
    {
        var (h, clock) = Cup(new DateTimeOffset(2027, 1, 4, 0, 5, 0, TimeSpan.FromHours(3)));
        await RunAsync(h, clock, clock.Now.AddMinutes(1));
        Assert.Single(h.Gaps.Day(new DateOnly(2027, 1, 4))!.Matches);

        h.Bzzoiro.On("/api/v2/events/?date_from", List(Event(9, "Galatasaray SK", "Konyaspor", 11, 15, CupKickoff)));
        clock.Now = CupKickoff.AddMinutes(-50);
        Assert.Empty(await RunAsync(h, clock, CupKickoff.AddMinutes(30)));
        Assert.Empty(h.Gaps.Day(new DateOnly(2027, 1, 4))!.Matches);

        var (off, offClock) = Cup(new DateTimeOffset(2027, 1, 4, 0, 5, 0, TimeSpan.FromHours(3)));
        off.Use(FootballSourceName.ApiFootball);
        Assert.Empty(await RunAsync(off, offClock, CupKickoff));
    }
}
