using System.Net;
using System.Net.Http.Json;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using MatchForecast.Api.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

public class MatchesApiIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public MatchesApiIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetMatches_ReturnsOkWithMatchSummaries()
    {
        // Arrange
        var mockOdds = new Mock<IOddsProvider>();
        var sampleMatch = new MatchSummary(1, DateTimeOffset.Now, "Premier League", "England", "Arsenal", "Chelsea", "NS");
        mockOdds.Setup(o => o.GetMatchesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([sampleMatch]);

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockOdds.Object);
            });
        }).CreateAuthorizedClient();

        // Act (tarih verilmezse bugün; normal kullanıcı yalnızca bugünü ve yarını görebilir)
        var response = await client.GetAsync("/api/matches");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var matches = await response.Content.ReadFromJsonAsync<List<MatchSummary>>();
        Assert.NotNull(matches);
        Assert.Single(matches);
        Assert.Equal("Arsenal", matches[0].HomeTeam);
        Assert.Equal("Chelsea", matches[0].AwayTeam);
    }

    // Canlı da bitmiş de maçın istatistikleri herkese açık.
    [Fact]
    public async Task GetStatistics_LiveAndFinished_AreOpenToAll()
    {
        var live = new MatchSummary(7, DateTimeOffset.Now, "Süper Lig", "Turkey", "Galatasaray", "Rizespor", "2H");
        var finished = live with { Id = 8, Status = "FT" };
        var stats = new MatchStatistics(new TeamMatchStats(14, 6, 58, 5, 1, 0, 9, 1.74), new TeamMatchStats(6, 2, 42, 3, 2, 0, 11, 0.68));
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(live);
        mockOdds.Setup(o => o.GetMatchAsync(8, It.IsAny<CancellationToken>())).ReturnsAsync(finished);
        mockOdds.Setup(o => o.GetStatisticsAsync(It.IsAny<MatchSummary>(), It.IsAny<CancellationToken>())).ReturnsAsync(stats);
        var factory = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(mockOdds.Object)));
        var user = factory.CreateAuthorizedClient("User");

        Assert.Equal(HttpStatusCode.OK, (await user.GetAsync("/api/matches/8/statistics")).StatusCode);

        var response = await user.GetAsync("/api/matches/7/statistics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(58, (await response.Content.ReadFromJsonAsync<MatchStatistics>())!.Home.Possession);
    }

    // Oyuncu puanları herkese açık; puan yoksa (maç bitmedi / henüz gelmedi) 204.
    [Fact]
    public async Task GetPlayerRatings_IsOpenToAll_NoContentWhenMissing()
    {
        var finished = new MatchSummary(9, DateTimeOffset.Now, "Süper Lig", "Turkey", "Beşiktaş", "Samsunspor", "FT");
        var live = finished with { Id = 10, Status = "2H" };
        var ratings = new MatchPlayerRatings([new PlayerRating(1, "Rafa Silva", null, "M", 27, 90, 8.1, false, false, 1, 1)], []);
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(9, It.IsAny<CancellationToken>())).ReturnsAsync(finished);
        mockOdds.Setup(o => o.GetMatchAsync(10, It.IsAny<CancellationToken>())).ReturnsAsync(live);
        mockOdds.Setup(o => o.GetPlayerRatingsAsync(finished, It.IsAny<CancellationToken>())).ReturnsAsync(ratings);
        mockOdds.Setup(o => o.GetPlayerRatingsAsync(live, It.IsAny<CancellationToken>())).ReturnsAsync((MatchPlayerRatings?)null);
        var user = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(mockOdds.Object)))
            .CreateAuthorizedClient("User");

        var response = await user.GetAsync("/api/matches/9/ratings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(8.1, (await response.Content.ReadFromJsonAsync<MatchPlayerRatings>())!.Home[0].Rating!.Value);
        Assert.Equal(HttpStatusCode.NoContent, (await user.GetAsync("/api/matches/10/ratings")).StatusCode);
    }

    // Bet365 oranları herkese açık; bet365 oran vermediyse 204, maç yoksa 404.
    [Fact]
    public async Task GetBet365Odds_IsOpenToAll_NoContentWhenMissing()
    {
        var match = new MatchSummary(13, DateTimeOffset.Now.AddHours(3), "Premier League", "England", "Aston Villa", "Leeds", "NS");
        var bet365 = new Bet365Odds(2.2, 3.5, 3.2, 1.7, 2.1, 1.6, 2.25, null, null, null, null);
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(13, It.IsAny<CancellationToken>())).ReturnsAsync(match);
        mockOdds.Setup(o => o.GetMatchAsync(14, It.IsAny<CancellationToken>())).ReturnsAsync(match with { Id = 14 });
        mockOdds.Setup(o => o.GetMatchAsync(15, It.IsAny<CancellationToken>())).ReturnsAsync((MatchSummary?)null);
        mockOdds.Setup(o => o.GetMarketOddsAsync(13, It.IsAny<CancellationToken>())).ReturnsAsync(new MarketOdds(1, null, null, null, null, null, Bet365: bet365));
        mockOdds.Setup(o => o.GetMarketOddsAsync(14, It.IsAny<CancellationToken>())).ReturnsAsync(new MarketOdds(1, null, null, null, null, null));
        var user = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(mockOdds.Object)))
            .CreateAuthorizedClient("User");

        var response = await user.GetAsync("/api/matches/13/bet365");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(bet365, await response.Content.ReadFromJsonAsync<Bet365Odds>());
        Assert.Equal(HttpStatusCode.NoContent, (await user.GetAsync("/api/matches/14/bet365")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync("/api/matches/15/bet365")).StatusCode);
    }

    // Teknik direktör tahminden bağımsız: bitmiş maçta resmi 11'deki ad, yoksa API-Football kaydı; ikisi de yoksa 204.
    [Fact]
    public async Task GetCoaches_PrefersLineupCoach_FallsBackToRegistered()
    {
        var finished = new MatchSummary(11, DateTimeOffset.Now.AddHours(-3), "Süper Lig", "Turkey", "Kasımpaşa", "Göztepe", "FT",
            HomeTeamId: 1004, AwayTeamId: 994);
        var unknown = finished with { Id = 12, HomeTeamId = null, AwayTeamId = null };
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(11, It.IsAny<CancellationToken>())).ReturnsAsync(finished);
        mockOdds.Setup(o => o.GetMatchAsync(12, It.IsAny<CancellationToken>())).ReturnsAsync(unknown);
        mockOdds.Setup(o => o.GetLineupsAsync(11, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<TeamLineup>)[new TeamLineup("Kasımpaşa", "4-2-3-1", [], TeamLineup.Official, "Alfred Schreuder")]);
        mockOdds.Setup(o => o.GetLineupsAsync(12, It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<TeamLineup>)[]);
        mockOdds.Setup(o => o.GetCoachAsync(1004, It.IsAny<CancellationToken>())).ReturnsAsync("Emre Belozoglu");
        mockOdds.Setup(o => o.GetCoachAsync(994, It.IsAny<CancellationToken>())).ReturnsAsync("Stanimir Stoilov");
        var user = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(mockOdds.Object)))
            .CreateAuthorizedClient("User");

        var response = await user.GetAsync("/api/matches/11/coaches");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new MatchCoaches("Alfred Schreuder", "Stanimir Stoilov"), await response.Content.ReadFromJsonAsync<MatchCoaches>());
        Assert.Equal(HttpStatusCode.NoContent, (await user.GetAsync("/api/matches/12/coaches")).StatusCode);
    }

    // Resmi 11 yokken (maç yarın) teknik direktör takımın son maçının kadrosundan: API-Football'un kaydı haftalarca eski kalabiliyor (Fenerbahçe'de ayrılan geçici hoca Dirk Kuyt hâlâ görünüyordu). Son maçın kadrosunda ad yoksa kayıt.
    [Fact]
    public async Task GetCoaches_BeforeLineups_UsesLastMatchCoach_OverStaleRegistry()
    {
        var upcoming = new MatchSummary(21, DateTimeOffset.Now.AddDays(1), "UEFA Champions League", "World", "LASK Linz", "Fenerbahçe", "NS",
            HomeTeamId: 616, AwayTeamId: 611);
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(21, It.IsAny<CancellationToken>())).ReturnsAsync(upcoming);
        mockOdds.Setup(o => o.GetRecentMatchesAsync(611, It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<TeamRecentMatch>)
        [
            new TeamRecentMatch(DateTimeOffset.Now.AddDays(-3), "Süper Lig", "W", 900),
            new TeamRecentMatch(DateTimeOffset.Now.AddDays(-10), "Süper Lig", "D", 800)
        ]);
        mockOdds.Setup(o => o.GetLineupsAsync(900, It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<TeamLineup>)
            [new TeamLineup("Kayserispor", "4-4-2", [], TeamLineup.Official, "Sinan Kaloğlu"), new TeamLineup("Fenerbahçe", "4-2-3-1", [], TeamLineup.Official, "Emre Belözoğlu")]);
        mockOdds.Setup(o => o.GetCoachAsync(611, It.IsAny<CancellationToken>())).ReturnsAsync("Dirk Kuyt");
        mockOdds.Setup(o => o.GetCoachAsync(616, It.IsAny<CancellationToken>())).ReturnsAsync("Dietmar Kühbauer");
        var user = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(mockOdds.Object)))
            .CreateAuthorizedClient("User");

        var response = await user.GetAsync("/api/matches/21/coaches");

        Assert.Equal(new MatchCoaches("Dietmar Kühbauer", "Emre Belözoğlu"), await response.Content.ReadFromJsonAsync<MatchCoaches>());
        mockOdds.Verify(o => o.GetLineupsAsync(21, It.IsAny<CancellationToken>()), Times.Never); // Maça 90 dk'dan çok var
    }

    // Hoca son maçından sonra ayrıldı (Feyenoord, Aralık 2026): kayıt ayrılışı ya da yeni hocayı gösteriyorsa son maçın kadrosundaki eski hoca gösterilmez.
    [Theory]
    [InlineData(true, "Pascal Bosschaart")]   // Yeni (geçici) hoca son maçtan sonra başladı
    [InlineData(false, null)]                 // Ayrılış kayıtta, yeni hoca henüz yok: eski hoca yerine boş
    public async Task GetCoaches_BeforeLineups_DropsLastMatchCoach_WhoLeftAfterIt(bool successorKnown, string? expected)
    {
        var upcoming = new MatchSummary(22, DateTimeOffset.Now.AddDays(1), "Eredivisie", "Netherlands", "Feyenoord", "Ajax", "NS",
            HomeTeamId: 209, AwayTeamId: 194);
        var lastKickoff = DateTimeOffset.Now.AddDays(-3);
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(22, It.IsAny<CancellationToken>())).ReturnsAsync(upcoming);
        mockOdds.Setup(o => o.GetRecentMatchesAsync(209, It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<TeamRecentMatch>)
            [new TeamRecentMatch(lastKickoff, "Eredivisie", "L", 950)]);
        mockOdds.Setup(o => o.GetLineupsAsync(950, It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<TeamLineup>)
            [new TeamLineup("Feyenoord", "4-3-3", [], TeamLineup.Official, "Giovanni van Bronckhorst")]);
        mockOdds.Setup(o => o.GetCoachRecordAsync(209, It.IsAny<CancellationToken>())).ReturnsAsync(successorKnown
            ? new TeamCoachRecord("Pascal Bosschaart", DateOnly.FromDateTime(lastKickoff.AddDays(1).Date), ["Giovanni van Bronckhorst"])
            : new TeamCoachRecord(null, null, ["Giovanni van Bronckhorst"]));
        mockOdds.Setup(o => o.GetCoachAsync(209, It.IsAny<CancellationToken>())).ReturnsAsync(successorKnown ? "Pascal Bosschaart" : null);
        mockOdds.Setup(o => o.GetCoachAsync(194, It.IsAny<CancellationToken>())).ReturnsAsync("John Heitinga");
        var user = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(mockOdds.Object)))
            .CreateAuthorizedClient("User");

        var coaches = await (await user.GetAsync("/api/matches/22/coaches")).Content.ReadFromJsonAsync<MatchCoaches>();

        Assert.Equal(expected, coaches!.Home);
    }

    // Son 5 maç tablosu herkese açık (üye ve admin aynı veriyi alır).
    [Fact]
    public async Task GetRecentForm_IsOpenToAll()
    {
        var match = new MatchSummary(31, DateTimeOffset.Now.AddDays(1), "UEFA Europa League", "World", "Bayer Leverkusen", "Beşiktaş", "NS",
            HomeTeamId: 168, AwayTeamId: 549);
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(31, It.IsAny<CancellationToken>())).ReturnsAsync(match);
        mockOdds.Setup(o => o.GetRecentMatchesAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync((IReadOnlyList<TeamRecentMatch>)
            [new TeamRecentMatch(DateTimeOffset.Now.AddDays(-5), "Bundesliga", "W", 1, "Gladbach", true, 3, 1)]);
        var factory = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(mockOdds.Object)));

        Assert.Equal(HttpStatusCode.OK, (await factory.CreateAuthorizedClient("Admin").GetAsync("/api/matches/31/recent-form")).StatusCode);

        var form = await factory.CreateAuthorizedClient("User").GetFromJsonAsync<MatchRecentForm>("/api/matches/31/recent-form");
        Assert.Equal(("Bayer Leverkusen", "Gladbach"), (form!.Home.Team, Assert.Single(form.Home.Last).Opponent));
        Assert.Equal((3, 1), (form.Home.Last[0].GoalsFor, form.Home.Last[0].GoalsAgainst));
    }

    [Fact]
    public async Task GetPopularMatches_ReturnsOkWithTopPopularMatches()
    {
        // Arrange
        var mockOdds = new Mock<IOddsProvider>();
        var sampleMatch = new MatchSummary(100, DateTimeOffset.Now, "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "NS");
        mockOdds.Setup(o => o.GetPopularMatchesAsync(It.IsAny<DateOnly>(), 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync([sampleMatch]);

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockOdds.Object);
            });
        }).CreateAuthorizedClient();

        // Act
        var response = await client.GetAsync("/api/matches/popular?count=10");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var matches = await response.Content.ReadFromJsonAsync<List<MatchSummary>>();
        Assert.NotNull(matches);
        Assert.Single(matches);
        Assert.Equal("Galatasaray", matches[0].HomeTeam);
        Assert.Equal("Fenerbahçe", matches[0].AwayTeam);
    }

    [Fact]
    public async Task GetForecast_ReturnsOk_WithStatsAndPredictions()
    {
        // Arrange
        var mockOdds = new Mock<IOddsProvider>();
        var mockAi = new Mock<IForecastAiClient>();

        var sampleMatch = new MatchSummary(10, DateTimeOffset.Now, "La Liga", "Spain", "Real Madrid", "Barcelona", "NS");
        mockOdds.Setup(o => o.GetMatchAsync(10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sampleMatch);

        var jsonAiResponse = """
        {
            "summary": "Real Madrid home advantage gives them an edge.",
            "homeGoals": { "expected": 1.7, "reasoning": "Strong home form." },
            "awayGoals": { "expected": 1.2, "reasoning": "Dangerous on the break." },
            "firstHalfGoals": { "expected": 1.2, "reasoning": "Open game." },
            "corners": { "expected": 9.8, "reasoning": "Both teams attack wide." },
            "yellowCards": { "expected": 5.1, "reasoning": "El Clasico intensity." },
            "redCards": { "expected": 0.3, "reasoning": "Heated derby." }
        }
        """;

        mockAi.Setup(a => a.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiCompletion(jsonAiResponse));

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockOdds.Object);
                services.AddSingleton(mockAi.Object);
            });
        }).CreateAuthorizedClient();

        // Act
        var response = await client.GetAsync("/api/matches/10/forecast");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<ForecastResult>();
        Assert.NotNull(result);
        Assert.Equal("Real Madrid", result.Match.HomeTeam);
        Assert.Equal("Real Madrid home advantage gives them an edge.", result.Summary.Tr);
        Assert.Equal(5, result.Predictions.Count);
        Assert.Contains(result.Stats, s => s.Metric == StatMetric.Corners && s.Lines.Count == 0);
        Assert.Equal(100, result.Outcomes.Home + result.Outcomes.Draw + result.Outcomes.Away);
    }

    [Fact]
    public async Task GetForecast_ReturnsNotFound_WhenMatchDoesNotExist()
    {
        // Arrange
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(888, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MatchSummary?)null);

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockOdds.Object);
            });
        }).CreateAuthorizedClient();

        // Act
        var response = await client.GetAsync("/api/matches/888/forecast");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}