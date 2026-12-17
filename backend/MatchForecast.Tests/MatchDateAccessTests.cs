using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MatchForecast.Infrastructure.ApiFootball;

namespace MatchForecast.Tests;

// Maç listesinde seçilebilen tarihler (normal kullanıcı: dün, bugün ve yarın; dün yalnızca analizi olan maçlar) ve "analiz edildi" işareti.
public class MatchDateAccessTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly MatchSummary Sample = new(7, DateTimeOffset.Now, "Premier League", "England", "Arsenal", "Chelsea", "NS");
    private static readonly MatchSummary Other = new(8, DateTimeOffset.Now, "Premier League", "England", "Liverpool", "Everton", "NS");

    private static string Day(int offset) => GuestAccess.Today.AddDays(offset).ToString("yyyy-MM-dd");

    private (HttpClient Client, IServiceProvider Services) Create(params string[] roles)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync([Sample, Other]);
        odds.Setup(o => o.GetPopularMatchesAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([Sample]);

        var testFactory = factory
            .WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(odds.Object)))
            .WithTestJwt();
        var client = testFactory.CreateClient();
        var token = testFactory.Services.GetRequiredService<JwtTokenService>().CreateAccessToken(1, "test", roles);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);

        return (client, testFactory.Services);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task User_CanViewYesterdayTodayAndTomorrow(int offset)
    {
        var (client, _) = Create(RoleNames.User);

        var response = await client.GetAsync($"/api/matches?date={Day(offset)}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(2)]
    public async Task User_CannotViewOtherDates(int offset)
    {
        var (client, _) = Create(RoleNames.User);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/matches?date={Day(offset)}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/matches/popular?date={Day(offset)}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/matches/analyzed?date={Day(offset)}")).StatusCode);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public async Task Admin_CanViewAnyDate(int offset)
    {
        var (client, _) = Create(RoleNames.Admin);

        var response = await client.GetAsync($"/api/matches?date={Day(offset)}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // API-Football listesi bitmiş maçları eler: dünün listesi kayıtlı analizlerden kurulur, skor maç sonucundan gelir.
    [Fact]
    public async Task Yesterday_ListsSavedAnalyses_WithFinalScore()
    {
        var (client, services) = Create(RoleNames.User);
        var kickoff = GuestAccess.Today.AddDays(-1).ToDateTime(new TimeOnly(20, 0));
        var finished = Other with { Kickoff = new DateTimeOffset(kickoff, TimeSpan.FromHours(3)) };
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Forecasts.Add(new ForecastRecord
            {
                FixtureId = finished.Id, Kickoff = kickoff, GeneratedAt = kickoff.AddHours(-12),
                ResultJson = JsonSerializer.Serialize(new { match = finished }, JsonSerializerOptions.Web)
            });
            db.MatchResults.Add(new MatchResult { FixtureId = finished.Id, Status = "FT", HomeGoals = 2, AwayGoals = 1 });
            await db.SaveChangesAsync();
        }

        var yesterday = await client.GetFromJsonAsync<List<MatchSummary>>($"/api/matches?date={Day(-1)}");
        var analyzed = await client.GetFromJsonAsync<List<int>>($"/api/matches/analyzed?date={Day(-1)}");
        var today = await client.GetFromJsonAsync<List<MatchSummary>>($"/api/matches?date={Day(0)}");

        var match = Assert.Single(yesterday!);
        Assert.Equal((Other.Id, "FT", 2, 1), (match.Id, match.Status, match.HomeGoals!.Value, match.AwayGoals!.Value));
        Assert.Equal(new[] { Other.Id }, analyzed);
        Assert.Equal(2, today!.Count); // Bugün API-Football listesi
    }

    [Fact]
    public async Task Guest_CannotViewYesterdaysSavedAnalysis()
    {
        var (client, _) = Create(RoleNames.Guest);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/matches/{Sample.Id}/forecast/saved")).StatusCode);
    }

    [Fact]
    public async Task Analyzed_ReturnsOnlyMatchesWithCachedForecast()
    {
        var (client, services) = Create(RoleNames.User);
        await services.GetRequiredService<IRedisCacheService>().SetAsync(ForecastService.CacheKey(Sample.Id), "x");

        var ids = await client.GetFromJsonAsync<List<int>>($"/api/matches/analyzed?date={Day(0)}");

        Assert.Equal(new[] { Sample.Id }, ids);
    }
}