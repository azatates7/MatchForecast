using System.Security.Claims;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Api.Services.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Seed;
using Microsoft.Extensions.Options;
using Xunit;

namespace MatchForecast.Tests;

public class ForecastDailyLimitTests
{
    private static ForecastDailyLimit Create(int limit = 5) =>
        new(new InMemoryRedisCacheService(), Options.Create(new ForecastOptions { DailyMatchLimit = limit }));

    private static ClaimsPrincipal User(string role, string sub = "42", params string[] permissions)
    {
        var claims = new List<Claim> { new("sub", sub), new(ClaimTypes.Role, role) };
        claims.AddRange(permissions.Select(p => new Claim(JwtTokenService.PermissionClaimType, p)));
        
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test", "sub", ClaimTypes.Role));
    }

    private static async Task OpenAsync(ForecastDailyLimit limit, ClaimsPrincipal user, int fixtureId)
    {
        Assert.True(await limit.CanOpenAsync(user, fixtureId));
        await limit.RecordAsync(user, fixtureId);
    }

    [Fact]
    public async Task User_CanOpenFiveDistinctMatches_ThenBlocked()
    {
        var limit = Create();
        var user = User(RoleNames.User);
        for (var id = 1; id <= 5; id++) 
            await OpenAsync(limit, user, id);

        Assert.False(await limit.CanOpenAsync(user, 6));
    }

    [Fact]
    public async Task ReopeningSameMatch_DoesNotUseQuota()
    {
        var limit = Create();
        var user = User(RoleNames.User);
        for (var i = 0; i < 10; i++) await OpenAsync(limit, user, 1);
        for (var id = 2; id <= 5; id++) await OpenAsync(limit, user, id);

        Assert.True(await limit.CanOpenAsync(user, 3)); // Bugün açılmış maç, sınır dolsa da açılır.
        Assert.False(await limit.CanOpenAsync(user, 6));
    }

    [Fact]
    public async Task CheckWithoutRecord_DoesNotUseQuota()
    {
        // AI hatası gibi başarısız analizlerde RecordAsync çağrılmaz; hak düşmemeli.
        var limit = Create(limit: 1);
        var user = User(RoleNames.User);

        Assert.True(await limit.CanOpenAsync(user, 1));
        Assert.True(await limit.CanOpenAsync(user, 2));
    }

    [Fact]
    public async Task UsersHaveSeparateCounters()
    {
        var limit = Create(limit: 1);
        await OpenAsync(limit, User(RoleNames.User, sub: "1"), 1);

        Assert.True(await limit.CanOpenAsync(User(RoleNames.User, sub: "2"), 2));
    }

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Guest)]
    public async Task AdminAndGuest_AreExempt(string role)
    {
        var limit = Create(limit: 1);
        var user = User(role);
        for (var id = 1; id <= 10; id++) 
            await OpenAsync(limit, user, id);

        Assert.True(limit.IsExempt(user));
    }

    [Fact]
    public async Task UnlimitedPermission_IsExempt()
    {
        var limit = Create(limit: 1);
        var user = User(RoleNames.User, "42", PermissionKeys.ForecastUnlimited);
        for (var id = 1; id <= 10; id++) 
            await OpenAsync(limit, user, id);
    }

    [Fact]
    public async Task ZeroLimit_MeansUnlimited()
    {
        var limit = Create(limit: 0);
        var user = User(RoleNames.User);
        for (var id = 1; id <= 10; id++) 
            await OpenAsync(limit, user, id);
    }
}