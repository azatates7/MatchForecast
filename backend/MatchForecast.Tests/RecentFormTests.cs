using System.Text.Json;
using MatchForecast.Models.Common;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Form API-Football'un oynanmış maçlarından, gösterilen maçın başlama saatine göre hesaplanır.
public class RecentFormTests
{
    private static readonly TimeSpan Tr = TimeSpan.FromHours(3);
    private static readonly int[] StartingElevenIds = [1, 2, 9, 10, 101, 102, 103, 104, 105, 106, 107];
    private static readonly string[] ExpectedRestedRegulars = ["Oyuncu 3", "Oyuncu 4", "Oyuncu 6", "Oyuncu 7", "Oyuncu 8"];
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

        Assert.Equal(new[] { "D", "W", "L" }, matches.Select(m => m.Result)); // En yeni önce; hazırlık ve oynanmamış maç yok
        Assert.Equal("Türkiye Kupası", matches[1].Competition);
        Assert.Equal((1501, 0), (matches[0].FixtureId, matches[1].FixtureId)); // Son maçın kadrosundan teknik direktör için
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
        Assert.Null(RecentForm.Apply(null, "Trabzonspor", [M(26, "W")], Day(30))!.Recent); // Eski önbellek kaydı: harf dizisi
    }

    // Seriler ve saha formu maç öncesinden (bu maç hariç), en yeni maçtan geriye sayılır.
    [Fact]
    public void ApplyStreaks_CountsBackFromLatestMatch_AndFiltersVenue()
    {
        TeamRecentMatch G(int day, string result, bool home, int gf, int ga) => M(day, result) with { IsHome = home, GoalsFor = gf, GoalsAgainst = ga, IsLeague = true };
        var recent = new[] { G(30, "L", true, 0, 1), G(26, "W", true, 3, 0), G(22, "W", false, 1, 0), G(18, "D", true, 2, 2), G(14, "L", false, 0, 1) };

        var form = RecentForm.ApplyStreaks(null, "Trabzonspor", true, recent, Day(30))!; // 30'undaki maç bu maç: sayılmaz

        Assert.Equal(new FormStreaks(Wins: 2, Unbeaten: 3, Scoring: 3, CleanSheets: 2, Winless: 0, Conceding: 0), form.Streaks);
        Assert.Equal("WD", form.VenueForm); // İç saha: 26 G, 18 B
    }

    // Saha formuna kupa ve Avrupa maçları karışmaz; seriler tüm resmi maçlardan sayılmaya devam eder.
    [Fact]
    public void ApplyStreaks_VenueForm_CountsOnlyLeagueMatches()
    {
        TeamRecentMatch G(int day, string result, bool? league) => M(day, result) with { IsHome = true, GoalsFor = 1, GoalsAgainst = 0, IsLeague = league };

        var form = RecentForm.ApplyStreaks(null, "Trabzonspor", true, [G(28, "W", false), G(24, "D", true), G(20, "W", null), G(16, "L", true)], Day(30))!;

        Assert.Equal("DL", form.VenueForm);
        Assert.Equal(3, form.Streaks!.Unbeaten);
    }

    [Theory]
    [InlineData("Regular Season - 15", true)]
    [InlineData("Apertura - 5", true)]
    [InlineData("Championship Round - 3", true)]
    [InlineData("League Stage - 6", false)]  // Avrupa lig aşaması
    [InlineData("League A - 3", false)]      // Uluslar Ligi
    [InlineData("Group Stage - 2", false)]
    [InlineData("Group A - 2", false)]
    [InlineData("Round of 16", false)]
    [InlineData("Final", false)]
    [InlineData(null, null)]
    public void IsLeagueRound_SeparatesLeagueWeeks_FromCupAndEurope(string? round, bool? expected) =>
        Assert.Equal(expected, ApiFootballOddsProvider.IsLeagueRound(round));

    // Öne çıkan oyuncular: ilk 11'de en çok başlayanlar ve golcüler, tekrarsız; payda takımın en yüksek maç sayısı.
    [Fact]
    public void KeyPlayers_TakesRegularsAndScorers_Once()
    {
        var stats = new[]
        {
            new PlayerSeasonStats(1, "A. Şimşir", 16, 15, 1300, 6, 3, 7.3),
            new PlayerSeasonStats(2, "Yedek Golcü", 10, 1, 300, 4, 0, 6.9),
            new PlayerSeasonStats(3, "Kaleci", 16, 16, 1440, 0, 0, 7.0),
        };

        var players = RecentForm.KeyPlayers(stats)!;

        Assert.Equal(new[] { 3, 1, 2 }, players.Select(p => p.PlayerId));
        Assert.Equal(new[] { KeyPlayerRoles.TopScorer, KeyPlayerRoles.TopAssister }, players[1].Roles!);
        Assert.All(players, p => Assert.Equal(16, p.TeamMatches));
        Assert.Null(RecentForm.KeyPlayers([]));
    }

    // Alan liderleri (top kapma, top kesme, çalım) ilk 11 listesinde olmasa da eklenir; değeri 0 olan alanda lider yoktur.
    [Fact]
    public void KeyPlayers_AddsCategoryLeaders_WithRoles()
    {
        var stats = Enumerable.Range(1, 11).Select(i => new PlayerSeasonStats(i, $"P{i}", 16, 16, 1440, 0, 0, null))
            .Append(new PlayerSeasonStats(50, "Yedek Kesici", 8, 0, 200, 0, 0, null, Tackles: 3, Interceptions: 9, Dribbles: 0))
            .Append(new PlayerSeasonStats(51, "Yedek Çalımcı", 6, 0, 150, 0, 0, null, Tackles: 12, Dribbles: 7))
            .ToList();

        var players = RecentForm.KeyPlayers(stats)!;

        Assert.Equal(new[] { KeyPlayerRoles.TopInterceptor }, players.Single(p => p.PlayerId == 50).Roles!);
        Assert.Equal(new[] { KeyPlayerRoles.TopTackler, KeyPlayerRoles.TopDribbler }, players.Single(p => p.PlayerId == 51).Roles!);
        Assert.DoesNotContain(players, p => p.Roles?.Contains(KeyPlayerRoles.TopScorer) == true); // Kimse gol atmadı
    }

    // Yolculuk: iç saha ev; deplasmanda aynı şehir ya da 300 km'ye kadar otobüs, daha uzak uçak; şehir / mesafe yoksa boş.
    [Fact]
    public async Task WithTravelAsync_UsesHomeCity_AndDistance()
    {
        TeamRecentMatch V(int day, bool home, string? city) => M(day, "W") with { IsHome = home, VenueCity = city };
        var all = new[] { V(30, true, "Trabzon"), V(26, false, "Rize"), V(22, false, "Sofia"), V(18, false, "Trabzon"), V(14, false, null) };
        var form = new TeamRecentForm("Trabzonspor", all);
        Task<double?> Distance(string from, string to) => Task.FromResult<double?>(to switch { "Rize" => 66, "Sofia" => 1050, _ => null });

        var travel = (await RecentForm.WithTravelAsync(form, all, null, Distance)).Last.Select(m => m.Travel);

        Assert.Equal(new[] { TeamRecentMatch.Home, TeamRecentMatch.Bus, TeamRecentMatch.Plane, TeamRecentMatch.Bus, null }, travel);
    }

    // players?team=&season=: yalnızca bu takımın satırları toplanır; puan maç sayısına göre ağırlıklı; kısa ad açılır.
    [Fact]
    public void ParsePlayerSeasonStats_SumsTeamRows_WeightedRating()
    {
        var root = JsonDocument.Parse("""
            { "response": [ { "player": { "id": 9, "name": "A. Şimşir", "firstname": "Aykut Can" }, "statistics": [
                { "team": { "id": 998 }, "games": { "appearences": 10, "lineups": 9, "minutes": 800, "rating": "7.400000" }, "goals": { "total": 4, "assists": 2 },
                  "tackles": { "total": 14, "blocks": 2, "interceptions": 6 }, "dribbles": { "attempts": 20, "success": 11 } },
                { "team": { "id": 998 }, "games": { "appearences": 5, "lineups": 5, "minutes": 450, "rating": "7.100000" }, "goals": { "total": 2, "assists": null } },
                { "team": { "id": 111 }, "games": { "appearences": 7, "lineups": 7, "minutes": 600, "rating": "6.5" }, "goals": { "total": 9, "assists": 1 } } ] } ] }
            """).RootElement;

        var p = Assert.Single(ApiFootballOddsProvider.ParsePlayerSeasonStats(root, 998));

        Assert.Equal("Aykut Şimşir", p.Name); // Kısaltılmış ad firstname'in ilk adıyla açılır
        Assert.Equal((15, 14, 1250, 6, 2, (double?)7.3), (p.Appearances, p.Starts, p.Minutes, p.Goals, p.Assists, p.Rating));
        Assert.Equal((14, 6, 11), (p.Tackles, p.Interceptions, p.Dribbles));
    }

    [Fact]
    public void HaversineKm_TrabzonToRize_IsAboutSixtyKm() =>
        Assert.InRange(MatchForecast.Infrastructure.Weather.OpenMeteoWeatherProvider.HaversineKm(41.0015, 39.7178, 41.0201, 40.5234), 60, 75);

    [Fact]
    public void Apply_KeepsCurrent_WhenNoApiData()
    {
        var current = new TeamForm("Rizespor", "WWDLW", 9, null, null, null);

        Assert.Same(current, RecentForm.Apply(current, "Rizespor", [], Day(30)));
        Assert.Null(RecentForm.Apply(null, "Rizespor", [], Day(30)));
    }

    // fixtures?team=&next=: takımın gözünden sonraki maçlar; hazırlık ve ertelenmiş maçlar atılır, en yakın önce.
    [Fact]
    public void ParseNextMatches_ReadsOpponentAndSide_AndSkipsFriendliesAndPostponed()
    {
        var root = JsonDocument.Parse("""
            { "response": [
              { "fixture": { "id": 9, "date": "2026-12-17T20:00:00+03:00", "status": { "short": "NS" } }, "league": { "name": "Süper Lig" },
                "teams": { "home": { "id": 1, "name": "Rizespor" }, "away": { "id": 645, "name": "Galatasaray" } } },
              { "fixture": { "id": 8, "date": "2026-12-14T19:00:00+03:00", "status": { "short": "NS" } }, "league": { "name": "Süper Lig" },
                "teams": { "home": { "id": 645, "name": "Galatasaray" }, "away": { "id": 2, "name": "Göztepe" } } },
              { "fixture": { "id": 7, "date": "2026-12-13T19:00:00+03:00", "status": { "short": "PST" } }, "league": { "name": "Süper Lig" },
                "teams": { "home": { "id": 645 }, "away": { "id": 3 } } },
              { "fixture": { "id": 6, "date": "2026-12-12T19:00:00+03:00", "status": { "short": "NS" } }, "league": { "name": "Friendlies Clubs" },
                "teams": { "home": { "id": 645 }, "away": { "id": 4 } } }
            ] }
            """).RootElement;

        var next = ApiFootballOddsProvider.ParseNextMatches(root, 645);

        Assert.Equal(new (int, string?, bool?)[] { (8, "Göztepe", true), (9, "Rizespor", false) }, next.Select(m => (m.FixtureId, m.Opponent, m.IsHome)));
    }

    // Sonraki maç bu maçtan sonraki ilk maçtır; bu maçın kendisi ve öncesi sayılmaz.
    [Fact]
    public void NextMatch_SkipsThisMatchAndEarlierOnes()
    {
        var match = new MatchSummary(5, Day(20), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "NS");
        var next = new[] { new TeamNextMatch(Day(20), "Süper Lig", 5), new TeamNextMatch(Day(23), "UEFA Europa League", 6, "Lyon", false), new TeamNextMatch(Day(27), "Süper Lig", 7) };

        Assert.Equal(6, RecentForm.NextMatch(next, match)!.FixtureId);
        Assert.Null(RecentForm.NextMatch([], match));
    }

    // Rotasyon: resmi 11'de olmayan düzenli oyuncular; sakat / cezalı olanlar ve az başlayanlar sayılmaz.
    [Fact]
    public void RestedRegulars_ListsRegularsMissingFromOfficialXi_ExceptAbsentOnes()
    {
        // 1..8 düzenli (14 maçın en az yarısında, 7-14 kez ilk 11), 9 ve 10 az başlamış (3 kez).
        var keyPlayers = Enumerable.Range(1, 10)
            .Select(i => new KeyPlayer(i, $"Oyuncu {i}", i <= 8 ? 15 - i : 3, 14, 0, 0, null))
            .ToList();
        var form = new TeamForm("Sunderland", "WDLWD", null, null, null, null, KeyPlayers: keyPlayers);
        // 11'de 1, 2, 9, 10 ve numarası bilinen 7 genç oyuncu var; 3..8 yok. 5 sakat.
        var xi = StartingElevenIds.Select(id => new LineupPlayer($"P{id}", PlayerId: id)).ToList();
        var lineup = new TeamLineup("Sunderland", "4-3-3", xi, TeamLineup.Official);
        var injured = new TeamAbsence("Sunderland", "Oyuncu 5", TeamAbsence.Injured, new LocalizedText("Diz", "Knee"), PlayerId: 5);

        Assert.Equal(ExpectedRestedRegulars, RecentForm.RestedRegulars(form, lineup, [injured]));
        // Muhtemel 11 ya da düzenli oyuncu bilgisi yoksa ölçülmez.
        Assert.Null(RecentForm.RestedRegulars(form, lineup with { Kind = TeamLineup.Probable }, []));
        Assert.Null(RecentForm.RestedRegulars(form with { KeyPlayers = null }, lineup, []));
        // Düzenli oyuncuların hepsi 11'deyse rotasyon yok (boş liste).
        var full = Enumerable.Range(1, 11).Select(id => new LineupPlayer($"P{id}", PlayerId: id)).ToList();
        Assert.Empty(RecentForm.RestedRegulars(form, lineup with { Players = full }, [])!);
    }
}