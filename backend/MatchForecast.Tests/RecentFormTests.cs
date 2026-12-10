using System.Text.Json;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Form API-Football'un oynanmış maçlarından, gösterilen maçın başlama saatine göre hesaplanır.
public class RecentFormTests
{
    private static readonly TimeSpan Tr = TimeSpan.FromHours(3);
    private static DateTimeOffset Day(int day, int hour = 20) => new(2026, 11, day, hour, 0, 0, Tr);

    private static TeamRecentMatch M(int day, string result, string competition = "Süper Lig") => new(Day(day), competition, result);

    [Fact]
    public void ParseRecentMatches_UsesTeamSide_WinnerFlag_AndSkipsFriendliesAndUnfinished()
    {
        var root = JsonDocument.Parse("""
            { "response": [
              { "fixture": { "id": 1501, "date": "2026-11-30T21:00:00+03:00", "status": { "short": "FT" } }, "league": { "name": "Süper Lig" },
                "teams": { "home": { "id": 549, "winner": null }, "away": { "id": 645, "winner": null } }, "goals": { "home": 1, "away": 1 } },
              { "fixture": { "date": "2026-11-26T20:45:00+03:00", "status": { "short": "PEN" } }, "league": { "name": "Türkiye Kupası" },
                "teams": { "home": { "id": 645, "winner": true }, "away": { "id": 3573, "winner": false } }, "goals": { "home": 2, "away": 2 } },
              { "fixture": { "date": "2026-11-22T19:00:00+03:00", "status": { "short": "FT" } }, "league": { "name": "Süper Lig" },
                "teams": { "home": { "id": 607, "winner": true }, "away": { "id": 645, "winner": false } }, "goals": { "home": 2, "away": 1 } },
              { "fixture": { "date": "2026-11-15T17:00:00+03:00", "status": { "short": "FT" } }, "league": { "name": "Friendlies Clubs" },
                "teams": { "home": { "id": 645, "winner": true }, "away": { "id": 9999, "winner": false } }, "goals": { "home": 5, "away": 0 } },
              { "fixture": { "date": "2026-12-04T20:00:00+03:00", "status": { "short": "NS" } }, "league": { "name": "Süper Lig" },
                "teams": { "home": { "id": 645, "winner": null }, "away": { "id": 1005, "winner": null } }, "goals": { "home": null, "away": null } }
            ] }
            """).RootElement;

        var matches = ApiFootballOddsProvider.ParseRecentMatches(root, 645);

        Assert.Equal(new[] { "D", "W", "L" }, matches.Select(m => m.Result)); // en yeni önce; hazırlık ve oynanmamış maç yok
        Assert.Equal("Türkiye Kupası", matches[1].Competition);
        Assert.Equal((1501, 0), (matches[0].FixtureId, matches[1].FixtureId)); // son maçın kadrosundan teknik direktör için
    }

    // Yöneticiye gösterilen son maçlar için rakip, saha ve skor takımın gözünden okunur.
    [Fact]
    public void ParseRecentMatches_ReadsOpponentSideAndScore()
    {
        var root = JsonDocument.Parse("""
            { "response": [
              { "fixture": { "id": 7, "date": "2026-11-22T19:00:00+03:00", "status": { "short": "FT" } }, "league": { "name": "Süper Lig" },
                "teams": { "home": { "id": 607, "name": "Konyaspor", "winner": false }, "away": { "id": 645, "name": "Beşiktaş", "winner": true } },
                "goals": { "home": 2, "away": 4 } }
            ] }
            """).RootElement;

        var m = Assert.Single(ApiFootballOddsProvider.ParseRecentMatches(root, 645));

        Assert.Equal(("Konyaspor", (bool?)false, (int?)4, (int?)2, "W"), (m.Opponent, m.IsHome, m.GoalsFor, m.GoalsAgainst, m.Result));
    }

    // Maç öncesi tablo: maçın kendisi ve sonrası girmez; en yeni 5 maç.
    [Fact]
    public void Before_ExcludesThisMatch_AndTakesLastFive()
    {
        var recent = new[] { M(30, "W"), M(26, "D"), M(22, "W"), M(18, "L"), M(14, "W"), M(10, "W"), M(6, "L") };

        var form = RecentForm.Before("Beşiktaş", recent, Day(30));

        Assert.Equal(new[] { 26, 22, 18, 14, 10 }, form.Last.Select(m => m.Kickoff.Day));
    }

    [Fact]
    public void Apply_IncludesFinishedMatchItself_AndUsesPreviousMatchForRest()
    {
        // Bitmiş maç (30 Kasım) açıldığında formun en yenisi o maçın sonucu; dinlenme için önceki maç (26 Kasım).
        var recent = new[] { M(30, "W", "DFB Pokal"), M(26, "D"), M(22, "W"), M(18, "L"), M(14, "W"), M(10, "W") };

        var form = RecentForm.Apply(null, "Bayern München", recent, Day(30))!;

        Assert.Equal("WDWLW", form.Last5);
        Assert.Equal(new DateOnly(2026, 11, 26), form.LastMatchDate);
        Assert.Equal("Bayern München", form.Team);
    }

    [Fact]
    public void Apply_IgnoresMatchesAfterKickoff_AndKeepsOtherFields()
    {
        // Eski bir maç açıldığında sonradan oynanan maçlar sayılmaz; puan durumundan gelen sıra / saha alanları korunur.
        var recent = new[] { M(30, "L"), M(26, "W"), M(22, "W"), M(18, "D") };
        var current = new TeamForm("Galatasaray", "LLLLL", 1, 7, 2.4, 0.6);

        var form = RecentForm.Apply(current, "Galatasaray", recent, Day(24))!;

        Assert.Equal("WD", form.Last5);
        Assert.Equal(new DateOnly(2026, 11, 22), form.LastMatchDate);
        Assert.Equal((1, 7, 2.4), (form.LeaguePosition!.Value, form.VenueMatches!.Value, form.VenueGoalsFor!.Value));
    }

    // Eleme turunda ilk maç aynı turnuvada ve aynı rakiple aranır; lig / lig aşaması maçında aranmaz.
    [Fact]
    public void FirstLeg_OnlyInKnockoutRounds_SameCompetitionAndOpponent()
    {
        var match = new MatchSummary(1, Day(30), "UEFA Europa League", "World", "Bayer Leverkusen", "Beşiktaş", "NS", Round: "Round of 16");
        TeamRecentMatch R(int day, string comp, string opp) => M(day, "L", comp) with { Opponent = opp, IsHome = false, GoalsFor = 1, GoalsAgainst = 2 };
        var recent = new[] { R(26, "Bundesliga", "Leipzig"), R(23, "UEFA Europa League", "Beşiktaş"), R(10, "UEFA Europa League", "Celtic") };

        Assert.Equal(23, RecentForm.FirstLeg(match, recent)!.Kickoff.Day);
        Assert.Null(RecentForm.FirstLeg(match with { Round = "League Stage - 6" }, recent));
        Assert.Null(RecentForm.FirstLeg(match with { Round = null }, recent));
    }

    [Theory]
    [InlineData("Round of 16", true)]
    [InlineData("Quarter-finals", true)]
    [InlineData("Knockout Round Play-offs", true)]
    [InlineData("Regular Season - 15", false)]
    [InlineData("League Stage - 6", false)]
    [InlineData("Group A - 3", false)]
    public void IsKnockout_SeparatesLeagueFromKnockoutRounds(string round, bool expected) =>
        Assert.Equal(expected, RecentForm.IsKnockout(round));

    // Rakip / skor varsa form satırında maç maç yazılsın diye son 5 maç Recent'te taşınır.
    [Fact]
    public void Apply_KeepsRecentDetails_WhenOpponentKnown()
    {
        var recent = new[] { M(26, "W") with { Opponent = "Rizespor", GoalsFor = 2, GoalsAgainst = 0 } };

        Assert.Equal("Rizespor", Assert.Single(RecentForm.Apply(null, "Trabzonspor", recent, Day(30))!.Recent!).Opponent);
        Assert.Null(RecentForm.Apply(null, "Trabzonspor", [M(26, "W")], Day(30))!.Recent); // eski önbellek kaydı: harf dizisi
    }

    [Fact]
    public void Apply_KeepsCurrent_WhenNoApiData()
    {
        var current = new TeamForm("Rizespor", "WWDLW", 9, null, null, null);

        Assert.Same(current, RecentForm.Apply(current, "Rizespor", [], Day(30)));
        Assert.Null(RecentForm.Apply(null, "Rizespor", [], Day(30)));
    }
}