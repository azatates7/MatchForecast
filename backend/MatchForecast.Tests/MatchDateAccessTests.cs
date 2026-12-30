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

    private (HttpClient Client, IServiceProvider Services) Create(params string[] roles) => Create(null, roles);

    private (HttpClient Client, IServiceProvider Services) Create(MatchSummary? opened, params string[] roles)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync([Sample, Other]);
        odds.Setup(o => o.GetPopularMatchesAsync(It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([Sample]);
        odds.Setup(o => o.GetMatchAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(opened);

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

    // Bitmiş ya da 60. dakikayı geçmiş maçta kayıtlı analiz herkese açık; misafir yalnızca bugünün kendi ligindeki maçlarda. Kayıt olmadığı için izinli istek 204 döner.
    [Theory]
    [InlineData(RoleNames.Guest, "Süper Lig", 0, "FT", 90, HttpStatusCode.NoContent)]
    [InlineData(RoleNames.Guest, "Süper Lig", 0, "2H", 61, HttpStatusCode.NoContent)]
    [InlineData(RoleNames.Guest, "Süper Lig", 0, "2H", 60, HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Guest, "Süper Lig", 0, "PST", null, HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Guest, "Süper Lig", -1, "FT", 90, HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Guest, "1. Lig", 0, "FT", 90, HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.User, "1. Lig", -30, "FT", 90, HttpStatusCode.NoContent)]
    [InlineData(RoleNames.User, "1. Lig", -30, "PST", null, HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.User, "1. Lig", -1, "PST", null, HttpStatusCode.NoContent)]
    public async Task SavedAnalysis_IsPublic_OnceMatchIsFinishedOrPastSixty(string role, string league, int dayOffset, string status, int? elapsed, HttpStatusCode expected)
    {
        var kickoff = new DateTimeOffset(GuestAccess.Today.AddDays(dayOffset).ToDateTime(new TimeOnly(12, 0)), TimeSpan.FromHours(3));
        var (client, _) = Create(new MatchSummary(9, kickoff, league, "Turkey", "Galatasaray", "Rizespor", status, elapsed), role);

        Assert.Equal(expected, (await client.GetAsync("/api/matches/9/forecast/saved")).StatusCode);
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