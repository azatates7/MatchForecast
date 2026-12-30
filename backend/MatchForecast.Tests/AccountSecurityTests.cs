using System.Net;
using System.Net.Http.Json;
using System.Text;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Security;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace MatchForecast.Tests;

// TOTP (RFC 6238), 2FA challenge token, kurtarma kodları, giriş kilitleme ve 2FA'lı giriş akışı.
public class AccountSecurityTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly IAppSettingsCrypto Crypto = new AesGcmAppSettingsCrypto(Convert.ToBase64String(new byte[32]));

    // ---------- TOTP ----------

    [Theory]
    // RFC 6238 Ek B, SHA1 (8 haneli değerlerin son 6 hanesi): 94287082, 07081804, 14050471, 89005924, 69279037.
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    public void Totp_MatchesRfc6238Vectors(long unixSeconds, string expected)
    {
        var secret = Encoding.ASCII.GetBytes("12345678901234567890");

        Assert.Equal(expected, Totp.Code(secret, Totp.StepAt(DateTimeOffset.FromUnixTimeSeconds(unixSeconds))));
    }

    [Fact]
    public void Totp_AcceptsAdjacentStep_RejectsReuseAndOldCodes()
    {
        var secret = Totp.NewSecret();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var step = Totp.StepAt(now);

        Assert.Equal(step - 1, Totp.Verify(secret, Totp.Code(secret, step - 1), now, null)); // 30 sn önceki kod
        Assert.Null(Totp.Verify(secret, Totp.Code(secret, step - 2), now, null));           // 60 sn önceki kod
        Assert.Null(Totp.Verify(secret, Totp.Code(secret, step), now, lastUsedStep: step));   // Aynı kod ikinci kez
        Assert.Equal(step, Totp.Verify(secret, "  " + Totp.Code(secret, step)[..3] + " " + Totp.Code(secret, step)[3..], now, null));
        Assert.Null(Totp.Verify(secret, "12345", now, null));
    }

    [Fact]
    public void Base32_EncodesRfc4648()
    {
        Assert.Equal("MZXW6YTBOI", Totp.ToBase32(Encoding.ASCII.GetBytes("foobar")));
    }

    // ---------- TwoFactorService ----------

    private static TwoFactorService Service(string jwtKey = "matchforecast-test-secret-key-32-bytes-min!")
    {
        var services = new ServiceCollection().AddSingleton(Crypto).BuildServiceProvider();

        return new TwoFactorService(services, Options.Create(new JwtOptions { SecretKey = jwtKey }), Options.Create(new AuthOptions()));
    }

    [Fact]
    public void Challenge_RoundTrips_AndRejectsTamperingAndExpiry()
    {
        var service = Service();
        var now = DateTimeOffset.Now;
        var challenge = service.CreateChallenge(new User { Id = 42 }, now);

        Assert.True(challenge.TwoFactorRequired);
        Assert.Equal(60, challenge.ExpiresInSeconds);
        Assert.Equal(42, service.ReadChallenge(challenge.TwoFactorToken, now.AddSeconds(59)));
        Assert.Equal(42, service.ReadChallenge(challenge.TwoFactorToken, now));
        Assert.Null(service.ReadChallenge(challenge.TwoFactorToken, now.AddSeconds(62)));               // Süresi doldu
        Assert.Null(Service("another-secret-key-another-secret-key!!").ReadChallenge(challenge.TwoFactorToken, now)); // Başka anahtar
        // İmzanın ilk harfi her zaman farklı bir harfle değiştirilir; sabit bir ek ("AA") yaklaşık 1000 imzadan birinin gerçek sonuyla aynı çıkar.
        var parts = challenge.TwoFactorToken.Split('.');
        var tampered = $"{parts[0]}.{(parts[1][0] == 'A' ? 'B' : 'A')}{parts[1][1..]}";
        Assert.Null(service.ReadChallenge(tampered, now));                                                // İmza bozuk
        Assert.Null(service.ReadChallenge("bozuk", now));
    }

    [Fact]
    public void SetupEnable_ThenRecoveryCodeWorksOnce()
    {
        var service = Service();
        var user = new User { Id = 1, UserName = "admin" };
        var now = DateTimeOffset.Now;

        var setup = service.Setup(user);
        Assert.StartsWith("otpauth://totp/", setup.OtpAuthUri);
        Assert.StartsWith("data:image/png;base64,", setup.QrCodePng);
        Assert.False(user.TwoFactorEnabled);

        var secret = Convert.FromBase64String(Crypto.Decrypt(user.TwoFactorSecret!));
        Assert.Null(service.Enable(user, "000000" == Totp.Code(secret, Totp.StepAt(now)) ? "111111" : "000000", now)); // Yanlış kod
        var codes = service.Enable(user, Totp.Code(secret, Totp.StepAt(now)), now)!;

        Assert.True(user.TwoFactorEnabled);
        Assert.Equal(TwoFactorService.RecoveryCodeCount, codes.Count);
        Assert.True(service.VerifyCode(user, codes[0].ToLowerInvariant(), now));  // büyük/küçük harf ve tire önemsiz
        Assert.False(service.VerifyCode(user, codes[0], now));                    // Tek kullanımlık
        Assert.Equal(TwoFactorService.RecoveryCodeCount - 1, TwoFactorService.Status(user).RecoveryCodesLeft);
    }

    // ---------- Giriş kilitleme ve 2FA'lı giriş (API) ----------

    private static Task<HttpResponseMessage> Login(HttpClient client, string password = TestAuth.Password) =>
        client.PostAsJsonAsync("/api/auth/token", new GetTokenRequest(TestAuth.UserName, password));

    [Fact]
    public async Task FiveWrongPasswords_LockAccount_EvenForCorrectPassword()
    {
        var app = factory.WithTestJwt();
        await app.SeedUserAsync();
        var client = app.CreateClient();

        for (var i = 1; i <= 4; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Locked, (await Login(client, "wrong")).StatusCode);   // 5. Hata kilitler
        Assert.Equal(HttpStatusCode.Locked, (await Login(client)).StatusCode);            // Doğru şifre de kilitli
    }

    [Fact]
    public async Task SuccessfulLogin_ResetsFailureCount()
    {
        var app = factory.WithTestJwt();
        await app.SeedUserAsync();
        var client = app.CreateClient();

        for (var i = 0; i < 4; i++)
            await Login(client, "wrong");
        Assert.Equal(HttpStatusCode.OK, (await Login(client)).StatusCode);
        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong")).StatusCode); // Sayaç sıfırlandı, kilit yok
    }

    [Fact]
    public async Task TwoFactorUser_GetsChallenge_ThenTokensWithCode()
    {
        var app = factory.WithTestJwt().WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(Crypto)));
        await app.SeedUserAsync();
        var secret = Totp.NewSecret();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(x => x.UserName == TestAuth.UserName);
            user.TwoFactorEnabled = true;
            user.TwoFactorSecret = Crypto.Encrypt(Convert.ToBase64String(secret));
            await db.SaveChangesAsync();
        }
        var client = app.CreateClient();

        var first = await Login(client);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var challenge = (await first.Content.ReadFromJsonAsync<TwoFactorChallengeResponse>())!;
        Assert.True(challenge.TwoFactorRequired);

        var wrong = await client.PostAsJsonAsync("/api/auth/2fa", new TwoFactorLoginRequest(challenge.TwoFactorToken, "000000" == Totp.Code(secret, Totp.StepAt(DateTimeOffset.Now)) ? "111111" : "000000"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var ok = await client.PostAsJsonAsync("/api/auth/2fa", new TwoFactorLoginRequest(challenge.TwoFactorToken, Totp.Code(secret, Totp.StepAt(DateTimeOffset.Now))));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var token = (await ok.Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.False(string.IsNullOrWhiteSpace(token.AccessToken));
    }
}