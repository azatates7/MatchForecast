using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatchForecast.Data.Configuration;
using MatchForecast.Infrastructure.Email;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatchForecast.Tests;

/// <summary>
/// Hesap silme (yumuşak silme) ve aynı e-postayla yeniden kayıt (bellek içi DB, sahte e-posta).
/// </summary>
public class AccountDeletionTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Email = "leaver@test.local";
    private static readonly DateTime FirstSignUp = new(2026, 1, 5, 10, 0, 0);

    [Fact]
    public async Task Delete_BlocksLogin_AndReRegistrationReopensSameAccount()
    {
        var testFactory = factory.WithTestJwt();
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
            .Last(m => m.To == email && Regex.IsMatch(m.Subject, @"\d{6}"));
        var verify = await client.PostAsJsonAsync("/api/auth/register/verify",
            new VerifyRegistrationRequest(email, Regex.Match(mail.Subject, @"\d{6}").Value));
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        return (await verify.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    // Bellek içi DB "now()" varsayılanını uygulamaz; ilk kayıt anı elle yazılır.
    private static async Task SetSignUpDateAsync(WebApplicationFactory<Program> testFactory, DateTime at)
    {
        using var scope = testFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(x => x.Email == Email);
        user.CreatedAt = at;
        user.FirstCreatedAt = at;
        await db.SaveChangesAsync();
    }
}