using System.Net;
using System.Net.Http.Json;
using MatchForecast.Api.Controllers;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Push;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MatchForecast.Tests;

// Favori maçlar ve push bildirimleri: yıldız uçları, abonelik doğrulaması ve dakikalık bildirim taraması.
public class FavoriteMatchesTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private const string Url = "/api/me/favorite-matches";

    // ---------- uçlar ----------

    [Fact]
    public async Task AddAndRemove_PerUser_RejectsFinishedMatch_ClosedToGuest()
    {
        var upcoming = new MatchSummary(501, DateTimeOffset.Now.AddHours(3), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "NS");
        var finished = upcoming with { Id = 502, Kickoff = DateTimeOffset.Now.AddHours(-3), Status = "FT" };
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchAsync(501, It.IsAny<CancellationToken>())).ReturnsAsync(upcoming);
        odds.Setup(o => o.GetMatchAsync(502, It.IsAny<CancellationToken>())).ReturnsAsync(finished);
        var testFactory = factory.WithTestJwt().WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(odds.Object)));
        var user1 = testFactory.CreateClientFor(31, [RoleNames.User]);
        var user2 = testFactory.CreateClientFor(32, [RoleNames.User]);

        await user1.PutAsync($"{Url}/501", null);
        var afterAdd = await (await user1.PutAsync($"{Url}/501", null)).Content.ReadFromJsonAsync<List<int>>();
        Assert.Equal(501, Assert.Single(afterAdd!));
        Assert.Empty((await user2.GetFromJsonAsync<List<int>>(Url))!);
        Assert.Equal(HttpStatusCode.BadRequest, (await user1.PutAsync($"{Url}/502", null)).StatusCode);

        var afterRemove = await (await user1.DeleteAsync($"{Url}/501")).Content.ReadFromJsonAsync<List<int>>();
        Assert.Empty(afterRemove!);

        var guest = testFactory.CreateClientFor(33, [RoleNames.Guest]);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync("/api/push/public-key")).StatusCode);
    }

    [Fact]
    public async Task PublicKey_IsNoContent_WhenPushIsNotConfigured()
    {
        var client = factory.WithTestJwt().CreateClientFor(34, [RoleNames.User]);

        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync("/api/push/public-key")).StatusCode);
    }

    [Fact]
    public async Task NotificationSettings_DefaultOn_SavedPerUser_ClosedToGuest()
    {
        const string url = "/api/me/notification-settings";
        var testFactory = factory.WithTestJwt();
        using (var scope = testFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new User { Id = 36, UserName = "notify36", Email = "notify36@test.local" });
            await db.SaveChangesAsync();
        }
        var client = testFactory.CreateClientFor(36, [RoleNames.User]);

        Assert.Equal(new NotificationSettingsController.NotificationSettings(true, true, true, true, false, true),
            await client.GetFromJsonAsync<NotificationSettingsController.NotificationSettings>(url));

        var saved = await client.PutAsJsonAsync(url, new NotificationSettingsController.NotificationSettings(false, true));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(new NotificationSettingsController.NotificationSettings(false, true, true, true, false, true), // Eski istemci yalnızca ikisini gönderir: diğerleri değişmez
            await client.GetFromJsonAsync<NotificationSettingsController.NotificationSettings>(url));

        var all = new NotificationSettingsController.NotificationSettings(true, false, false, false, true, false);
        Assert.Equal(all, await (await client.PutAsJsonAsync(url, all)).Content.ReadFromJsonAsync<NotificationSettingsController.NotificationSettings>());
        Assert.Equal(all, await client.GetFromJsonAsync<NotificationSettingsController.NotificationSettings>(url));

        var guest = testFactory.CreateClientFor(37, [RoleNames.Guest]);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Pending_ListsUpcomingFavoritesWithNotificationStatus()
    {
        var testFactory = factory.WithTestJwt();
        var now = Common.Extensions.IstanbulTime.Now.DateTime;
        using (var scope = testFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new User { Id = 38, UserName = "pending38", Email = "pending38@test.local", KickoffNotificationsOff = true });
            MatchFavorite Fav(int id, DateTime kickoff, DateTime? lineups = null, DateTime? started = null) => new()
            {
                UserId = 38, FixtureId = id, HomeTeam = $"H{id}", AwayTeam = $"A{id}", Kickoff = kickoff,
                LineupsNotifiedAt = lineups, KickoffNotifiedAt = started
            };
            db.MatchFavorites.AddRange(
                Fav(701, now.AddHours(5)),                                   // Kadro bekliyor, başlama kapalı
                Fav(702, now.AddMinutes(30), lineups: now.AddMinutes(-5)),   // Kadro gitti, başlama kapalı: beklenen yok
                Fav(703, now.AddHours(-3)),                                  // Çoktan başladı: listede yok
                Fav(704, now.AddHours(2), now, now));                        // İkisi de gitti
            await db.SaveChangesAsync();
        }
        var client = testFactory.CreateClientFor(38, [RoleNames.User]);

        var pending = await client.GetFromJsonAsync<List<FavoriteMatchesController.PendingFavorite>>($"{Url}/pending");

        var only = Assert.Single(pending!);
        Assert.Equal(701, only.FixtureId);
        Assert.Equal(FavoriteMatchesController.Pending, only.LineupsStatus);
        Assert.Equal(FavoriteMatchesController.Off, only.KickoffStatus);
        Assert.Equal("H701", only.HomeTeam);
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("https://web.push.apple.com/QK0abc", true)]
    [InlineData("https://wns2-db5p.notify.windows.com/w/?token=abc", true)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", false)]       // https değil
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc", false)] // Varsayılan port değil
    [InlineData("https://googleapis.com.evil.example/abc", false)]
    [InlineData("https://169.254.169.254/latest", false)]
    public void IsPushEndpoint_AcceptsOnlyBrowserPushServices(string endpoint, bool expected)
    {
        Assert.Equal(expected, PushController.IsPushEndpoint(endpoint));
    }

    // ---------- bildirim taraması ----------

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 19, 20, 0, TimeSpan.FromHours(3));
    private static readonly PushOptions PushOpts = new() { PublicKey = "pub", PrivateKey = "priv" };

    private sealed class FakeSender : IPushSender
    {
        public List<(string Endpoint, PushMessage Message)> Sent { get; } = [];
        public HashSet<string> GoneEndpoints { get; } = [];
        public bool Enabled => true;

        public Task<PushSendResult> SendAsync(UserPushSubscription subscription, PushMessage message, CancellationToken cancellationToken)
        {
            if (GoneEndpoints.Contains(subscription.Endpoint))
                return Task.FromResult(PushSendResult.Gone);

            Sent.Add((subscription.Endpoint, message));

            return Task.FromResult(PushSendResult.Sent);
        }
    }

    private static AppDbContext NewDb() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static MatchSummary Match(DateTimeOffset kickoff, string status = "NS") =>
        new(900, kickoff, "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", status);

    private static async Task SeedAsync(AppDbContext db, DateTimeOffset kickoff)
    {
        foreach (var userId in new[] { 1, 2 })
            db.MatchFavorites.Add(new MatchFavorite
            {
                UserId = userId, FixtureId = 900, HomeTeam = "Galatasaray", AwayTeam = "Fenerbahçe",
                Kickoff = TimeZoneInfo.ConvertTime(kickoff, Common.Extensions.IstanbulTime.Zone).DateTime
            });
        db.PushSubscriptions.AddRange(
            new UserPushSubscription { UserId = 1, Endpoint = "https://fcm.googleapis.com/u1", P256dh = "k", Auth = "a", Language = "tr" },
            new UserPushSubscription { UserId = 2, Endpoint = "https://fcm.googleapis.com/u2", P256dh = "k", Auth = "a", Language = "en" },
            new UserPushSubscription { UserId = 3, Endpoint = "https://fcm.googleapis.com/u3", P256dh = "k", Auth = "a" }); // Favorisi yok
        await db.SaveChangesAsync();
    }

    private static Task<int> ScanAsync(AppDbContext db, IOddsProvider odds, FakeSender sender, DateTimeOffset now) =>
        FavoriteNotificationWorker.ScanAsync(db, odds, new PushNotifier(db, sender), PushOpts, now, NullLogger.Instance, CancellationToken.None);

    private static Mock<IOddsProvider> Odds(MatchSummary match, int lineups)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchAsync(900, It.IsAny<CancellationToken>())).ReturnsAsync(match);
        odds.Setup(o => o.GetLineupsAsync(900, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Enumerable.Range(0, lineups).Select(i => new TeamLineup($"T{i}", "4-4-2", [], TeamLineup.Official)).ToList());

        return odds;
    }

    [Fact]
    public async Task Scan_SendsLineupsOnce_WhenAnnounced_InEachUsersLanguage()
    {
        await using var db = NewDb();
        var kickoff = Now.AddMinutes(40);
        await SeedAsync(db, kickoff);
        var sender = new FakeSender();
        var odds = Odds(Match(kickoff), lineups: 2);

        Assert.Equal(2, await ScanAsync(db, odds.Object, sender, Now));
        Assert.Equal(0, await ScanAsync(db, odds.Object, sender, Now.AddMinutes(1))); // Bir kez

        Assert.Equal(["https://fcm.googleapis.com/u1", "https://fcm.googleapis.com/u2"], sender.Sent.Select(s => s.Endpoint).Order());
        Assert.Equal("Kadrolar açıklandı", sender.Sent.Single(s => s.Endpoint.EndsWith("u1")).Message.Title);
        Assert.Equal("Lineups announced", sender.Sent.Single(s => s.Endpoint.EndsWith("u2")).Message.Title);
        Assert.Equal("/match/900", sender.Sent[0].Message.Url);
        Assert.Contains("20:00", sender.Sent.Single(s => s.Endpoint.EndsWith("u1")).Message.Body);
    }

    [Fact]
    public async Task Scan_SkipsUsersWhoTurnedTheNotificationOff_ButStillMarksThem()
    {
        await using var db = NewDb();
        var kickoff = Now.AddMinutes(40);
        await SeedAsync(db, kickoff);
        db.Users.Add(new User { Id = 1, UserName = "u1", Email = "u1@test.local", LineupNotificationsOff = true });
        db.Users.Add(new User { Id = 2, UserName = "u2", Email = "u2@test.local", KickoffNotificationsOff = true });
        await db.SaveChangesAsync();
        var sender = new FakeSender();

        Assert.Equal(1, await ScanAsync(db, Odds(Match(kickoff), lineups: 2).Object, sender, Now));
        Assert.EndsWith("u2", Assert.Single(sender.Sent).Endpoint); // Kadro bildirimi yalnızca açık olana
        Assert.All(await db.MatchFavorites.ToListAsync(), f => Assert.NotNull(f.LineupsNotifiedAt)); // Kapalı olan da işaretlenir

        sender.Sent.Clear();
        Assert.Equal(1, await ScanAsync(db, Odds(Match(kickoff, "1H"), lineups: 2).Object, sender, kickoff.AddMinutes(1)));
        Assert.EndsWith("u1", Assert.Single(sender.Sent).Endpoint); // Başlama bildirimi yalnızca açık olana
    }

    [Fact]
    public async Task Scan_SendsNothing_WhileLineupsAreMissing_OrBeforeLeadTime()
    {
        await using var db = NewDb();
        var kickoff = Now.AddMinutes(30);
        await SeedAsync(db, kickoff);
        var sender = new FakeSender();

        Assert.Equal(0, await ScanAsync(db, Odds(Match(kickoff), lineups: 0).Object, sender, Now));
        Assert.All(await db.MatchFavorites.ToListAsync(), f => Assert.Null(f.LineupsNotifiedAt)); // Sonra tekrar bakılır

        // 60 dakikadan fazla kala resmi 11'e hiç bakılmaz.
        var odds = Odds(Match(Now.AddMinutes(90)), lineups: 2);
        await using var db2 = NewDb();
        await SeedAsync(db2, Now.AddMinutes(55)); // Kayıttaki saat eski; güncel saat 90 dk sonra
        Assert.Equal(0, await ScanAsync(db2, odds.Object, sender, Now));
        odds.Verify(o => o.GetLineupsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        var moved = TimeZoneInfo.ConvertTime(Now.AddMinutes(90), Common.Extensions.IstanbulTime.Zone).DateTime;
        Assert.All(await db2.MatchFavorites.ToListAsync(), f => Assert.Equal(moved, f.Kickoff)); // Saat değişikliği kayda yazılır
    }

    [Fact]
    public async Task Scan_SendsKickoff_WhenLive_AndSkipsLateOrUnplayedMatches()
    {
        await using var db = NewDb();
        var kickoff = Now.AddMinutes(-2);
        await SeedAsync(db, kickoff);
        var sender = new FakeSender { GoneEndpoints = { "https://fcm.googleapis.com/u2" } };

        Assert.Equal(1, await ScanAsync(db, Odds(Match(kickoff, "1H"), lineups: 2).Object, sender, Now));
        Assert.Equal("Maç başladı", Assert.Single(sender.Sent).Message.Title); // Kadro bildirimi maç başlayınca kapanır
        Assert.All(await db.MatchFavorites.ToListAsync(), f => Assert.NotNull(f.LineupsNotifiedAt));
        Assert.DoesNotContain(await db.PushSubscriptions.ToListAsync(), s => s.UserId == 2); // 410: abonelik silindi

        // Tarama gecikti (başlayalı 25 dk): işaretlenir, gönderilmez. Ertelenen maç: sessizce kapanır.
        foreach (var (status, minutes) in new[] { ("2H", -18), ("PST", 10) })
        {
            await using var late = NewDb();
            var k = Now.AddMinutes(minutes);
            await SeedAsync(late, k);
            var s = new FakeSender();
            Assert.Equal(0, await ScanAsync(late, Odds(Match(status == "2H" ? Now.AddMinutes(-25) : k, status), 2).Object, s, Now));
            Assert.All(await late.MatchFavorites.ToListAsync(), f => Assert.NotNull(f.KickoffNotifiedAt));
        }
    }

    [Fact]
    public async Task Scan_DeletesFavorites_TwoDaysAfterKickoff()
    {
        await using var db = NewDb();
        await SeedAsync(db, Now.AddDays(-3));

        await ScanAsync(db, new Mock<IOddsProvider>().Object, new FakeSender(), Now);

        Assert.Empty(await db.MatchFavorites.ToListAsync());
    }
}