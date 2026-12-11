using System.Net;
using System.Net.Http.Json;
using MatchForecast.Api.Services.Matches;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MatchForecast.Tests;

// Admin paneli Maç bilgileri: yayıncı kanalını maç bazında elle düzeltme (match_overrides, MatchOverrideStore).
public class MatchInfoTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const int FixtureId = 1635637;
    private const string Url = "/api/admin/match-info";

    private WebApplicationFactory<Program> WithMatch()
    {
        var match = new MatchSummary(FixtureId, DateTimeOffset.Now, "UEFA Champions League", "World", "Arsenal", "Real Madrid", "NS");
        var mockOdds = new Mock<IOddsProvider>();
        mockOdds.Setup(o => o.GetMatchAsync(FixtureId, It.IsAny<CancellationToken>())).ReturnsAsync(match);

        return factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(mockOdds.Object)));
    }

    [Fact]
    public async Task Save_NormalizesBroadcast_ListsIt_AndEmptyValueClearsIt()
    {
        var admin = WithMatch().CreateAuthorizedClient("Admin");

        var saved = await (await admin.PutAsJsonAsync($"{Url}/{FixtureId}", new MatchInfoRequest("  tabii spor 1 ")))
            .Content.ReadFromJsonAsync<MatchInfoResponse>();
        Assert.Equal("Tabii Spor 1", saved!.Broadcast);
        Assert.Equal("Arsenal – Real Madrid", saved.MatchLabel);

        var list = await admin.GetFromJsonAsync<List<MatchInfoResponse>>(Url);
        Assert.Equal(FixtureId, Assert.Single(list!).FixtureId);

        var cleared = await (await admin.PutAsJsonAsync($"{Url}/{FixtureId}", new MatchInfoRequest(""))).Content.ReadFromJsonAsync<MatchInfoResponse>();
        Assert.Null(cleared!.Broadcast);
        Assert.Empty(await admin.GetFromJsonAsync<List<MatchInfoResponse>>(Url) ?? []);
    }

    [Fact]
    public async Task UnknownMatch_Returns404_AndUserIsForbidden()
    {
        var testFactory = WithMatch();
        var admin = testFactory.CreateAuthorizedClient("Admin");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"{Url}/999", new MatchInfoRequest("Tabii Spor"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"{Url}/{FixtureId}")).StatusCode);

        var user = testFactory.CreateAuthorizedClient("User");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(Url)).StatusCode);
    }

    [Fact]
    public async Task Store_CachesAll_UntilInvalidated()
    {
        var services = new ServiceCollection();
        var databaseName = Guid.NewGuid().ToString();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(databaseName));
        using var provider = services.BuildServiceProvider();
        var store = new MatchOverrideStore(provider.GetRequiredService<IServiceScopeFactory>(), new InMemoryRedisCacheService(),
            NullLogger<MatchOverrideStore>.Instance);

        await AddAsync(provider, 1, "Tabii Spor 1");
        Assert.Equal("Tabii Spor 1", (await store.GetBroadcastsAsync())[1]);

        // Panel dışı değişiklik önbellek süresince görünmez; kayıt sonrası temizlenince görünür.
        await AddAsync(provider, 2, "S Sport");
        Assert.False((await store.GetBroadcastsAsync()).ContainsKey(2));
        await store.InvalidateAsync();
        Assert.Equal("S Sport", (await store.GetBroadcastsAsync())[2]);
    }

    private static async Task AddAsync(IServiceProvider provider, int fixtureId, string broadcast)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.MatchOverrides.Add(new MatchOverride { FixtureId = fixtureId, MatchLabel = "A – B", Broadcast = broadcast, UpdatedAt = DateTime.Now });
        await db.SaveChangesAsync();
    }
}