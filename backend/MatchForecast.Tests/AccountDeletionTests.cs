using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Infrastructure.Email;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatchForecast.Tests;

/// <summary>
/// Hesap silme (yumuşak silme), aynı e-postayla yeniden kayıt ve şifre değiştirme (bellek içi DB, sahte e-posta).
/// </summary>
public partial class AccountDeletionTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Email = "leaver@test.local";
    private static readonly DateTime FirstSignUp = new(2026, 1, 5, 10, 0, 0);

    [GeneratedRegex(@"\d{6}")]
    private static partial Regex SixDigitCode();

    [Fact]
    public async Task Delete_BlocksLogin_AndReRegistrationReopensAsFreshAccount()
    {
        var testFactory = factory.WithTestJwt();
        await SeedRolesAsync(testFactory);
        var client = testFactory.CreateClient();
        var token = await RegisterAsync(testFactory, client, "leaver", "First-Password-123");
        await SetSignUpDateAsync(testFactory, FirstSignUp);

        // Silme: 204, oturum kapanır (refresh token geçersiz), satır kalır.
        using (var delete = new HttpRequestMessage(HttpMethod.Delete, "/api/me"))
        {
            delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(delete)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(token.RefreshToken))).StatusCode);

        // Doğru şifreyle giriş: 410 ve kayıt formunu dolduracak ad / e-posta; yanlış şifrede yine 401 (durum sızmaz).
        var login = await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("leaver", "First-Password-123"));
        Assert.Equal(HttpStatusCode.Gone, login.StatusCode);
        var problem = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("accountDeleted").GetBoolean());
        Assert.Equal(Email, problem.GetProperty("email").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("leaver", "Wrong-Password-123"))).StatusCode);

        // Aynı e-postayla yeniden kayıt (farklı kullanıcı adıyla): yeni satır açılmaz, hesap geri açılır.
        await RegisterAsync(testFactory, client, "comeback", "Second-Password-123");
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("comeback", "Second-Password-123"))).StatusCode);

        using var scope = testFactory.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(x => x.Email == Email);
        Assert.False(user.IsDeleted);
        Assert.Null(user.DeletedAt);
        Assert.Equal("comeback", user.UserName);
        Assert.Equal(FirstSignUp, user.FirstCreatedAt);
        Assert.True(user.CreatedAt > FirstSignUp);

        // Yepyeni hesap hissi: favoriler ve tercihler silinmiş, yalnızca varsayılan rol var.
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.UserFavoriteLeagues.AnyAsync(x => x.UserId == user.Id));
        Assert.False(await db.MatchFavorites.AnyAsync(x => x.UserId == user.Id));
        Assert.False(user.LineupNotificationsOff);
        Assert.False(user.GoalNotificationsOff);
        Assert.False(user.HalfTimeNotificationsOn);
        Assert.Equal([RoleNames.User], await db.UserRoles.Where(x => x.UserId == user.Id).Select(x => x.Role.Name).ToListAsync());
    }

    [Fact]
    public async Task ChangePassword_WrongCurrent_Rejected_RightCurrent_SwitchesPasswordAndSessions()
    {
        var testFactory = factory.WithTestJwt();
        var client = testFactory.CreateClient();
        var token = await RegisterAsync(testFactory, client, "changer", "Old-Password-123", "changer@test.local");

        Assert.Equal(HttpStatusCode.BadRequest, (await ChangePasswordAsync(client, token, "Wrong-Password-123", "New-Password-123")).StatusCode);

        var changed = await ChangePasswordAsync(client, token, "Old-Password-123", "New-Password-123");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotNull((await changed.Content.ReadFromJsonAsync<TokenResponse>())?.AccessToken);

        // Eski oturum kapanır; eski şifre artık geçmez, yenisi geçer.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(token.RefreshToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("changer", "Old-Password-123"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("changer", "New-Password-123"))).StatusCode);
    }

    private static async Task<HttpResponseMessage> ChangePasswordAsync(HttpClient client, TokenResponse token, string current, string next)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/me/password")
        {
            Content = JsonContent.Create(new ChangePasswordRequest(current, next))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Register_KeepsDeletedAccountsUserName_ForOthers()
    {
        var testFactory = factory.WithTestJwt();
        var client = testFactory.CreateClient();
        var token = await RegisterAsync(testFactory, client, "keeper", "First-Password-123", "keeper@test.local");
        using (var delete = new HttpRequestMessage(HttpMethod.Delete, "/api/me"))
        {
            delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            await client.SendAsync(delete);
        }

        // Silinmiş hesabın kullanıcı adı başka e-postayla alınamaz.
        var response = await client.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("keeper", "someone.else@test.local", "Other-Password-123", null));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    private static async Task<TokenResponse> RegisterAsync(WebApplicationFactory<Program> testFactory, HttpClient client, string userName,
        string password, string email = Email)
    {
        Assert.Equal(HttpStatusCode.Accepted,
            (await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest(userName, email, password, null))).StatusCode);
        var mail = ((FakeEmailSender)testFactory.Services.GetRequiredService<IEmailSender>()).Sent
            .Last(m => m.To == email && SixDigitCode().IsMatch(m.Subject));
        var verify = await client.PostAsJsonAsync("/api/auth/register/verify",
            new VerifyRegistrationRequest(email, SixDigitCode().Match(mail.Subject).Value));
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        return (await verify.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    // Bellek içi DB'de migration çalışmaz; yeniden açılan hesaba verilecek varsayılan "User" rolü için sistem rolleri eklenir.
    private static async Task SeedRolesAsync(WebApplicationFactory<Program> testFactory)
    {
        using var scope = testFactory.Services.CreateScope();
        await RoleSeed.SeedAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), false, CancellationToken.None);
    }

    // Bellek içi DB "now()" varsayılanını uygulamaz; ilk kayıt anı elle yazılır. Silmede temizlenecek favoriler ve tercih de eklenir.
    private static async Task SetSignUpDateAsync(WebApplicationFactory<Program> testFactory, DateTime at)
    {
        using var scope = testFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(x => x.Email == Email);
        user.CreatedAt = at;
        user.FirstCreatedAt = at;
        user.LineupNotificationsOff = true;
        user.GoalNotificationsOff = true;
        user.HalfTimeNotificationsOn = true;
        db.UserFavoriteLeagues.Add(new UserFavoriteLeague { UserId = user.Id, League = "Turkey / Süper Lig", CreatedAt = at });
        db.MatchFavorites.Add(new MatchFavorite { UserId = user.Id, FixtureId = 1, Kickoff = at, HomeTeam = "A", AwayTeam = "B", CreatedAt = at });
        await db.SaveChangesAsync();
    }
}