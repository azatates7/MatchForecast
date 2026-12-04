using System.Text.Json;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Canlı skor: API-Football fikstür cevabındaki goals alanı maç listesine taşınır (ek istek yok).
public class LiveScoreTests
{
    private static JsonElement Fixture(string goals, string status = """{ "short": "2H", "elapsed": 67, "extra": null }""") =>
        JsonDocument.Parse($$"""
            { "fixture": { "id": 5, "date": "2026-11-29T20:00:00+03:00", "referee": null, "status": {{status}} },
              "league": { "name": "Süper Lig", "country": "Turkey" },
              "teams": { "home": { "name": "Galatasaray" }, "away": { "name": "Fenerbahçe" } },
              "goals": {{goals}} }
            """).RootElement.Clone();

    [Fact]
    public void ParseFixture_ReadsLiveScore()
    {
        var m = ApiFootballOddsProvider.ParseFixture(Fixture("""{ "home": 2, "away": 1 }"""));

        Assert.Equal((2, 1, 67), (m.HomeGoals, m.AwayGoals, m.Elapsed));
    }

    [Fact]
    public void ParseFixture_LeavesScoreNull_BeforeKickoff()
    {
        var m = ApiFootballOddsProvider.ParseFixture(Fixture("""{ "home": null, "away": null }""", """{ "short": "NS", "elapsed": null }"""));

        Assert.Null(m.HomeGoals);
        Assert.Null(m.AwayGoals);
    }
}