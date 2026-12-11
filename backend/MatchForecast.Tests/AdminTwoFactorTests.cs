using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Security;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Xunit;

namespace MatchForecast.Tests;

// Admin için zorunlu 2FA (geçiş süresi yok): 2FA'sı kapalı Admin yönetim yetkisi alamaz, kurulum ekranına yönlenir.
public class AdminTwoFactorTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string AdminName = "yonetici";
    private static readonly IAppSettingsCrypto Crypto = new AesGcmAppSettingsCrypto(Convert.ToBase64String(new byte[32]));

    private WebApplicationFactory<Program> App() =>
        factory.WithTestJwt().WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(Crypto)));

    private static async Task<int> SeedAdminAsync(WebApplicationFactory<Program> app, byte[]? secret = null)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();

        var admin = new User { UserName = AdminName, Email = "yonetici@test.local" };
        admin.PasswordHash = hasher.HashPassword(admin, TestAuth.Password);
        admin.UserRoles.Add(new UserRole { Role = new Role { Name = RoleNames.Admin, IsSystem = true } });
        if (secret is not null)
        {
            admin.TwoFactorEnabled = true;
            admin.TwoFactorSecret = Crypto.Encrypt(Convert.ToBase64String(secret));
        }

        db.Users.Add(admin);
        await db.SaveChangesAsync();

        return admin.Id;
    }

    private static Task<HttpResponseMessage> Login(HttpClient client) =>
        client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest(AdminName, TestAuth.Password));

    private static void UseToken(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    [Fact]
    public async Task AdminWithoutTwoFactor_GetsNoAdminRights_AndIsAskedToSetUp()
    {
        var app = App();
        await SeedAdminAsync(app);
        var client = app.CreateClient();

        var token = (await (await Login(client)).Content.ReadFromJsonAsync<TokenResponse>())!;
        var jwt = new JsonWebToken(token.AccessToken);
        Assert.DoesNotContain(jwt.Claims, c => c.Type == JwtTokenService.RoleClaimType && c.Value == RoleNames.Admin);
        Assert.DoesNotContain(jwt.Claims, c => c.Type == JwtTokenService.PermissionClaimType);

        UseToken(client, token.AccessToken);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        Assert.True(me!.TwoFactorRequired);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me/2fa")).StatusCode); // kurulum ekranı açılabilir
    }

    [Fact]
    public async Task AdminWithTwoFactor_GetsAdminRights_AfterCode()
    {
        var app = App();
        var secret = Totp.NewSecret();
        await SeedAdminAsync(app, secret);
        var client = app.CreateClient();

        var challenge = (await (await Login(client)).Content.ReadFromJsonAsync<TwoFactorChallengeResponse>())!;
        Assert.True(challenge.TwoFactorRequired);
        var ok = await client.PostAsJsonAsync("/api/auth/2fa",
            new TwoFactorLoginRequest(challenge.TwoFactorToken, Totp.Code(secret, Totp.StepAt(DateTimeOffset.Now))));
        var token = (await ok.Content.ReadFromJsonAsync<TokenResponse>())!;

        var jwt = new JsonWebToken(token.AccessToken);
        Assert.Contains(jwt.Claims, c => c.Type == JwtTokenService.RoleClaimType && c.Value == RoleNames.Admin);
        Assert.Contains(jwt.Claims, c => c.Type == JwtTokenService.TwoFactorClaimType);

        UseToken(client, token.AccessToken);
        Assert.False((await client.GetFromJsonAsync<MeResponse>("/api/me"))!.TwoFactorRequired);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task Admin_CannotDisableTwoFactor()
    {
        var app = App();
        var secret = Totp.NewSecret();
        var id = await SeedAdminAsync(app, secret);
        var client = app.CreateClientFor(id, [RoleNames.Admin]);

        var response = await client.PostAsJsonAsync("/api/me/2fa/disable",
            new TwoFactorCodeRequest(Totp.Code(secret, Totp.StepAt(DateTimeOffset.Now))));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}