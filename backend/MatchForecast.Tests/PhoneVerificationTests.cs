using System.Net;
using System.Net.Http.Json;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Infrastructure.Sms;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatchForecast.Tests;

// Yöneticinin kurtarma telefonu: SMS koduyla ekleme / değiştirme, numaranın hash'lenmesi ve SMS ile şifre kurtarma (PhoneVerificationService).
public class PhoneVerificationTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Phone = "+905321234567";
    private const string Email = "yonetici@test.local";

    [Theory]
    [InlineData("0532 123 45 67", "+905321234567")]
    [InlineData("5321234567", "+905321234567")]
    [InlineData("+90 (532) 123-45-67", "+905321234567")]
    [InlineData("00905321234567", "+905321234567")]
    [InlineData("0212 123 45 67", null)]
    [InlineData("12345", null)]
    [InlineData("+90 0532 123 45 67", "+905321234567")]
    [InlineData("+90 212 123 45 67", null)]
    [InlineData("+44 7700 900123", "+447700900123")]
    [InlineData("0049 151 23456789", "+4915123456789")]
    [InlineData("+1 (415) 555-2671", "+14155552671")]
    [InlineData("+0 123 456 789", null)]
    [InlineData("+44 12", null)]
    public void Normalize_AcceptsTurkishMobile_AndInternationalNumbers(string input, string? expected) =>
        Assert.Equal(expected, PhoneVerificationService.Normalize(input));

    [Theory]
    [InlineData(Phone, "+90 5** *** ** 67")]
    [InlineData("+447700900123", "+447 ******* 23")]
    public void Hint_MasksAllButPrefixAndLastTwoDigits(string e164, string expected) =>
        Assert.Equal(expected, PhoneVerificationService.Hint(e164));

    [Theory]
    [InlineData(Phone, "5321234567")]
    [InlineData("+447700900123", "00447700900123")]
    public void NetgsmNumber_UsesDomesticFormForTurkey_AndInternationalPrefixOtherwise(string e164, string expected) =>
        Assert.Equal(expected, NetgsmSmsSender.NetgsmNumber(e164));

    [Fact]
    public async Task Admin_AddsPhone_OnlyAfterSmsCode_AndOnlyHashIsStored()
    {
        var app = factory.WithTestJwt();
        var id = await SeedAdminAsync(app);
        var client = app.CreateClientFor(id, [RoleNames.Admin]);

        var start = await client.PostAsJsonAsync("/api/me/phone", new PhoneRequest("0532 123 45 67"));
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        Assert.False((await client.GetFromJsonAsync<PhoneStatusResponse>("/api/me/phone"))!.Verified); // Kod girilmeden alan değişmez

        var code = await Sms(app).WaitForCodeAsync(Phone);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/me/phone/verify", new PhoneCodeRequest(WrongCode(code)))).StatusCode);
        var verify = await client.PostAsJsonAsync("/api/me/phone/verify", new PhoneCodeRequest(code));
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        var status = (await verify.Content.ReadFromJsonAsync<PhoneStatusResponse>())!;
        Assert.True(status.Verified);
        Assert.Equal("+90 5** *** ** 67", status.Hint);

        using var scope = app.Services.CreateScope();
        var user = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(x => x.Id == id);
        Assert.True(user.TelephoneVerified);
        Assert.Equal(64, user.Telephone!.Length);
        Assert.DoesNotContain("5321234567", user.Telephone);
        Assert.Equal(scope.ServiceProvider.GetRequiredService<PhoneVerificationService>().Hash(Phone), user.Telephone);
    }

    [Fact]
    public async Task NonAdmin_CannotUsePhoneEndpoints()
    {
        var app = factory.WithTestJwt();
        var id = await SeedAdminAsync(app, admin: false);
        var client = app.CreateClientFor(id, [RoleNames.User]);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/me/phone")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/me/phone", new PhoneRequest(Phone))).StatusCode);
        Assert.Empty(Sms(app).Sent);
    }

    [Fact]
    public async Task Recovery_WithMatchingPhone_GivesResetToken_ThatResetsPassword()
    {
        var app = factory.WithTestJwt();
        await SeedAdminAsync(app, verifiedPhone: Phone);
        var client = app.CreateClient();

        var start = await client.PostAsJsonAsync("/api/auth/phone-recovery", new PhoneRecoveryRequest(Email, "0532 123 45 67"));
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);

        var code = await Sms(app).WaitForCodeAsync(Phone);
        var verify = await client.PostAsJsonAsync("/api/auth/phone-recovery/verify", new PhoneRecoveryVerifyRequest(Email, code));
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        var reset = (await verify.Content.ReadFromJsonAsync<PhoneRecoveryResponse>())!;
        var done = await client.PostAsJsonAsync("/api/auth/reset-password", new ResetPasswordRequest(reset.ResetToken, "New-Password-456"));
        Assert.Equal(HttpStatusCode.NoContent, done.StatusCode);
    }

    [Fact]
    public async Task Recovery_WithOtherPhone_AnswersTheSame_ButSendsNothing()
    {
        var app = factory.WithTestJwt();
        await SeedAdminAsync(app, verifiedPhone: Phone);
        var client = app.CreateClient();

        var start = await client.PostAsJsonAsync("/api/auth/phone-recovery", new PhoneRecoveryRequest(Email, "0533 999 88 77"));
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        await Task.Delay(300);

        Assert.Empty(Sms(app).Sent);
        var verify = await client.PostAsJsonAsync("/api/auth/phone-recovery/verify", new PhoneRecoveryVerifyRequest(Email, "123456"));
        Assert.Equal(HttpStatusCode.BadRequest, verify.StatusCode);
    }

    private static FakeSmsSender Sms(WebApplicationFactory<Program> app) => (FakeSmsSender)app.Services.GetRequiredService<ISmsSender>();

    private static string WrongCode(string code) => code == "000000" ? "111111" : "000000";

    private static async Task<int> SeedAdminAsync(WebApplicationFactory<Program> app, bool admin = true, string? verifiedPhone = null)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();

        var user = new User { UserName = "yonetici", Email = Email };
        user.PasswordHash = hasher.HashPassword(user, TestAuth.Password);
        if (admin)
            user.UserRoles.Add(new UserRole { Role = new Role { Name = RoleNames.Admin, IsSystem = true } });

        if (verifiedPhone is not null)
        {
            user.Telephone = scope.ServiceProvider.GetRequiredService<PhoneVerificationService>().Hash(verifiedPhone);
            user.TelephoneHint = PhoneVerificationService.Hint(verifiedPhone);
            user.TelephoneVerified = true;
        }

        db.Users.Add(user);
        await db.SaveChangesAsync();

        return user.Id;
    }
}