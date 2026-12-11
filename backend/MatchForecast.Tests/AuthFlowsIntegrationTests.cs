using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using MatchForecast.Infrastructure.Email;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Configuration;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatchForecast.Tests;

// Kayıt, şifre sıfırlama ve Google ile giriş akışları (bellek içi DB, sahte e-posta ve sahte Google doğrulayıcı ile).
public class AuthFlowsIntegrationTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    // Kayıt iki adımlı: önce e-postaya kod gider (kullanıcı oluşmaz), kod doğrulanınca hesap açılır ve giriş yapılır.
    [Fact]
    public async Task Register_SendsCode_AndVerifyCreatesConfirmedUser()
    {
        var testFactory = factory.WithTestJwt();
        var client = testFactory.CreateClient();
        const string email = "new.user@test.local";

        var start = await client.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("NewUser", email, "New-Password-123", "Yeni Kullanıcı"));
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var pending = await start.Content.ReadFromJsonAsync<RegistrationPendingResponse>();
        Assert.Equal(email, pending!.Email);
        Assert.InRange(pending.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3));

        // Kod doğrulanmadan kullanıcı yoktur; giriş yapılamaz.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("newuser", "New-Password-123"))).StatusCode);

        var code = SentCode(testFactory, email);
        var wrong = code == "000000" ? "111111" : "000000";
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/auth/register/verify", new VerifyRegistrationRequest(email, wrong))).StatusCode);

        var verify = await client.PostAsJsonAsync("/api/auth/register/verify", new VerifyRegistrationRequest(email, code));
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var token = await verify.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.False(string.IsNullOrWhiteSpace(token!.AccessToken));

        // Kayıt sonrası aynı bilgilerle giriş yapılabilir (kullanıcı adı küçük harfe çevrilmiş olsa da).
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("newuser", "New-Password-123"))).StatusCode);
        using var scope = testFactory.Services.CreateScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(x => x.UserName == "newuser")).EmailConfirmed);

        // Kod tek kullanımlıktır.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/auth/register/verify", new VerifyRegistrationRequest(email, code))).StatusCode);

        // Kayıt tamamlanınca hoş geldin e-postası gider (arka planda, kullanıcı adıyla).
        var sent = ((FakeEmailSender)testFactory.Services.GetRequiredService<IEmailSender>()).Sent;
        for (var i = 0; i < 50 && !sent.Any(m => m.To == email && !Regex.IsMatch(m.Subject, @"\d{6}")); i++)
            await Task.Delay(100);
        var welcome = sent.Single(m => m.To == email && !Regex.IsMatch(m.Subject, @"\d{6}"));
        Assert.Contains("newuser", welcome.Body);
    }

    [Fact]
    public async Task Register_DropsPendingSignUp_AfterTooManyWrongCodes()
    {
        var testFactory = factory.WithTestJwt();
        var client = testFactory.CreateClient();
        const string email = "brute@test.local";
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("brute", email, "New-Password-123", null))).StatusCode);
        var code = SentCode(testFactory, email);
        var wrong = code == "000000" ? "111111" : "000000";

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.BadRequest,
                (await client.PostAsJsonAsync("/api/auth/register/verify", new VerifyRegistrationRequest(email, wrong))).StatusCode);

        // 5. hatalı denemede bekleyen kayıt silindi: doğru kod da artık işe yaramaz.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/api/auth/register/verify", new VerifyRegistrationRequest(email, code))).StatusCode);
    }

    [Fact]
    public async Task Register_RejectsDisposableEmail_WithoutSendingMail()
    {
        var testFactory = factory.WithTestJwt();

        var response = await testFactory.CreateClient().PostAsJsonAsync("/api/auth/register",
            new RegisterRequest("tempuser", "someone@mailinator.com", "New-Password-123", null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(((FakeEmailSender)testFactory.Services.GetRequiredService<IEmailSender>()).Sent);
    }

    [Theory]
    [InlineData("a@mailinator.com", true)]
    [InlineData("a@x.yopmail.com", true)]
    [InlineData("a@gmail.com", false)]
    [InlineData("a@notmailinator.com", false)]
    public void DisposableEmailDomains_MatchesDomainAndSubdomains(string email, bool expected) =>
        Assert.Equal(expected, DisposableEmailDomains.IsDisposable(email));

    // Kod e-posta konusunda ve gövdesinde 6 hane olarak gider.
    private static string SentCode(WebApplicationFactory<Program> testFactory, string email)
    {
        var mail = ((FakeEmailSender)testFactory.Services.GetRequiredService<IEmailSender>()).Sent.Last(m => m.To == email && Regex.IsMatch(m.Subject, @"\d{6}"));

        return Regex.Match(mail.Subject, @"\d{6}").Value;
    }

    [Fact]
    public async Task Register_ReturnsConflict_ForTakenUserName()
    {
        var testFactory = factory.WithTestJwt();
        await testFactory.SeedUserAsync();

        var response = await testFactory.CreateClient().PostAsJsonAsync("/api/auth/register",
            new RegisterRequest(TestAuth.UserName, "other@test.local", "New-Password-123", null));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task ForgotPassword_ReturnsNoContent_ForUnknownEmail_WithoutSendingMail()
    {
        var testFactory = factory.WithTestJwt();
        var client = testFactory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest("nobody@test.local"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(((FakeEmailSender)testFactory.Services.GetRequiredService<IEmailSender>()).Sent);
    }

    [Fact]
    public async Task ResetPassword_ChangesPassword_AndLinkIsSingleUse()
    {
        var testFactory = factory.WithTestJwt();
        await testFactory.SeedUserAsync();
        var client = testFactory.CreateClient();
        var email = $"{TestAuth.UserName}@test.local";

        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PostAsJsonAsync("/api/auth/forgot-password", new ForgotPasswordRequest(email))).StatusCode);

        var mailBody = await ((FakeEmailSender)testFactory.Services.GetRequiredService<IEmailSender>()).WaitForBodyAsync(email);
        var resetToken = Uri.UnescapeDataString(Regex.Match(mailBody, "resetToken=([^\"&]+)").Groups[1].Value);

        var reset = await client.PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest(resetToken, "Brand-New-Pass-1"));
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest(TestAuth.UserName, TestAuth.Password))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest(TestAuth.UserName, "Brand-New-Pass-1"))).StatusCode);

        var reuse = await client.PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest(resetToken, "Another-Pass-123"));
        Assert.Equal(HttpStatusCode.BadRequest, reuse.StatusCode);
    }

    [Fact]
    public async Task GoogleLogin_CreatesUserOnce_AndLinksAccount()
    {
        var testFactory = factory.WithTestJwt();
        var client = testFactory.CreateClient();
        var request = new GoogleLoginRequest(FakeGoogleIdTokenValidator.ValidToken);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/google", request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/google", request)).StatusCode);

        using var scope = testFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.Include(x => x.Logins).SingleAsync();
        Assert.Equal(FakeGoogleIdTokenValidator.User.Email, user.Email);
        Assert.True(user.EmailConfirmed);
        Assert.Single(user.Logins);

        // Hoş geldin e-postası yalnızca hesap ilk açıldığında gider (ikinci giriş yeni kayıt değildir).
        var mail = await ((FakeEmailSender)testFactory.Services.GetRequiredService<IEmailSender>()).WaitForBodyAsync(user.Email);
        Assert.Contains(FakeGoogleIdTokenValidator.User.Name!, mail); // Google kaydında kullanıcı adı değil, ad ve Google ile giriş yazılır
        await Task.Delay(200);
        Assert.Single(((FakeEmailSender)testFactory.Services.GetRequiredService<IEmailSender>()).Sent, m => m.To == user.Email);
    }

    [Fact]
    public async Task GoogleLogin_LinkingUnverifiedAccount_RemovesPasswordAndSessions()
    {
        // Saldırgan, kurbanın e-postasıyla (doğrulanmadan) şifreli hesap açar ve bir oturumu açık kalır.
        var testFactory = factory.WithTestJwt();
        var client = testFactory.CreateClient();
        // Kayıt artık e-posta koduyla doğrulandığı için bu durum yalnızca doğrulama öncesinden kalan hesaplarda olabilir:
        // hesap doğrudan veritabanına (EmailConfirmed=false) eklenir.
        using (var seedScope = testFactory.Services.CreateScope())
        {
            var seedDb = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hasher = seedScope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
            var attacker = new User { UserName = "attacker", Email = FakeGoogleIdTokenValidator.User.Email };
            attacker.PasswordHash = hasher.HashPassword(attacker, "Attacker-Pass-123");
            seedDb.Users.Add(attacker);
            await seedDb.SaveChangesAsync();
        }
        var login = await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("attacker", "Attacker-Pass-123"));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var attackerToken = (await login.Content.ReadFromJsonAsync<TokenResponse>())!;

        // E-postanın gerçek sahibi Google ile girer; hesap ona bağlanır.
        var google = await client.PostAsJsonAsync("/api/auth/google", new GoogleLoginRequest(FakeGoogleIdTokenValidator.ValidToken));
        Assert.Equal(HttpStatusCode.OK, google.StatusCode);
        var ownerToken = (await google.Content.ReadFromJsonAsync<TokenResponse>())!;

        // Saldırganın şifresi ve refresh token'ı artık çalışmaz.
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest("attacker", "Attacker-Pass-123"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(attackerToken.RefreshToken))).StatusCode);

        // Saldırganın eski token denemesi, gerçek sahibin oturumunu düşürmemeli (reuse detection tetiklenmez).
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(ownerToken.RefreshToken))).StatusCode);

        using var scope = testFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.Include(x => x.Logins).SingleAsync();
        Assert.Null(user.PasswordHash);
        Assert.True(user.EmailConfirmed);
        Assert.Single(user.Logins);
    }

    [Fact]
    public async Task GoogleLogin_LinkingVerifiedAccount_KeepsPassword()
    {
        // Doğrulanmış e-postalı hesapta (ör. admin) Google bağlantısı şifreyi silmez.
        var testFactory = factory.WithTestJwt();
        await testFactory.SeedUserAsync();
        using (var scope = testFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seeded = await db.Users.SingleAsync(x => x.UserName == TestAuth.UserName);
            seeded.Email = FakeGoogleIdTokenValidator.User.Email;
            seeded.EmailConfirmed = true;
            await db.SaveChangesAsync();
        }

        var client = testFactory.CreateClient();
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/google", new GoogleLoginRequest(FakeGoogleIdTokenValidator.ValidToken))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest(TestAuth.UserName, TestAuth.Password))).StatusCode);
    }

    [Fact]
    public async Task GoogleLogin_ReturnsUnauthorized_ForInvalidToken()
    {
        var client = factory.WithTestJwt().CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/google", new GoogleLoginRequest("forged-token"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}