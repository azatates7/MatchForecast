using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Push;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MatchForecast.Tests;

// Maç sürerken giden bildirimler: gol, gol iptali, kırmızı kart, devre arası, maç sonu.
public class LiveMatchNotificationsTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 12, 8, 20, 0, 0, TimeSpan.FromHours(3));

    private readonly List<(string User, PushMessage Message)> _sent = [];

    private sealed class Sender(List<(string, PushMessage)> sent) : IPushSender
    {
        public bool Enabled => true;

        public Task<PushSendResult> SendAsync(UserPushSubscription subscription, PushMessage message, CancellationToken cancellationToken)
        {
            sent.Add((subscription.Endpoint, message));

            return Task.FromResult(PushSendResult.Sent);
        }
    }

    private static AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task AddFavoriteAsync(AppDbContext db, int userId, string language = "tr", Action<User>? settings = null)
    {
        var user = new User { Id = userId, UserName = $"u{userId}", Email = $"u{userId}@test.local" };
        settings?.Invoke(user);
        db.Users.Add(user);
        db.MatchFavorites.Add(new MatchFavorite
        {
            UserId = userId, FixtureId = 900, HomeTeam = "Kuzeyspor", AwayTeam = "Limangücü",
            Kickoff = TimeZoneInfo.ConvertTime(Kickoff, IstanbulTime.Zone).DateTime
        });
        db.PushSubscriptions.Add(new UserPushSubscription { UserId = userId, Endpoint = $"u{userId}", P256dh = "k", Auth = "a", Language = language });
        await db.SaveChangesAsync();
    }

    private static MatchSummary Match(string status, int? home, int? away, int? elapsed) =>
        new(900, Kickoff, "Lig", "Ülke", "Kuzeyspor", "Limangücü", status, elapsed, HomeGoals: home, AwayGoals: away);

    private static MatchEvent Goal(int minute, string side, string player, string type = MatchEventTypes.Goal) => new(minute, null, side, type, player, null);

    // Bir tarama: maçın o dakikadaki hali. Dönüş: bu taramada giden başlıklar.
    private async Task<List<string>> ScanAsync(AppDbContext db, int minute, string status, int? home, int? away, params MatchEvent[] events)
    {
        var match = Match(status, home, away, minute > 0 ? minute : null);
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchAsync(900, It.IsAny<CancellationToken>())).ReturnsAsync(match);
        odds.Setup(o => o.GetLineupsAsync(900, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        odds.Setup(o => o.GetLiveSnapshotsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new LiveSnapshot(match, events)]);

        return await ScanAsync(db, minute, odds.Object);
    }

    private async Task<List<string>> ScanAsync(AppDbContext db, int minute, IOddsProvider odds)
    {
        _sent.Clear();
        await FavoriteNotificationWorker.ScanAsync(db, odds, new PushNotifier(db, new Sender(_sent)), new PushOptions { PublicKey = "p", PrivateKey = "p" },
            Kickoff.AddMinutes(minute), NullLogger.Instance, CancellationToken.None);

        return _sent.Select(s => s.Message.Title).ToList();
    }

    [Fact]
    public async Task WholeMatch_SendsEachEventOnce()
    {
        await using var db = NewDb();
        await AddFavoriteAsync(db, 1);
        var first = Goal(1, "home", "A. Demir");
        var penalty = Goal(66, "home", "M. Aydın", MatchEventTypes.PenaltyGoal);
        var red = new MatchEvent(70, null, "away", MatchEventTypes.SecondYellow, "E. Kaya", 5);
        var sameRed = red with { Type = MatchEventTypes.RedCard };

        Assert.Empty(await ScanAsync(db, -5, "NS", null, null));
        Assert.Equal(["Maç başladı", "GOL! Kuzeyspor 1-0 Limangücü"], await ScanAsync(db, 2, "1H", 1, 0, first)); // İlk dakikadaki gol kaçmaz
        Assert.Equal("1' A. Demir", _sent[1].Message.Body);
        Assert.Empty(await ScanAsync(db, 3, "1H", 1, 0, first));
        Assert.Empty(await ScanAsync(db, 47, "HT", 1, 0, first)); // Devre arası varsayılan kapalı

        Assert.Equal(["GOL! Kuzeyspor 2-0 Limangücü"], await ScanAsync(db, 67, "2H", 2, 0, first, penalty));
        Assert.Equal("66' M. Aydın (penaltı)", _sent[0].Message.Body);
        Assert.Equal("match-900-goal-2-0", _sent[0].Message.Tag);

        Assert.Equal(["Kırmızı kart: Limangücü"], await ScanAsync(db, 71, "2H", 2, 0, first, penalty, red, sameRed)); // Aynı oyuncu tek kart
        Assert.Equal("70' E. Kaya · Kuzeyspor 2-0 Limangücü", _sent[0].Message.Body);
        Assert.Empty(await ScanAsync(db, 72, "2H", 2, 0)); // Olaylar boş geldi
        Assert.Empty(await ScanAsync(db, 73, "2H", 2, 0, first, penalty, red)); // Aynı kart tekrar gitmez

        Assert.Equal(["Maç bitti: Kuzeyspor 2-0 Limangücü"], await ScanAsync(db, 112, "FT", 2, 0, first, penalty, red));
        Assert.Equal("Maç sona erdi.", _sent[0].Message.Body); // Kayıtlı tahmin yok
        Assert.Empty(await ScanAsync(db, 113, "FT", 2, 0, first, penalty, red));
    }

    [Fact]
    public async Task FavoriteAddedDuringTheMatch_DoesNotGetOldEvents()
    {
        await using var db = NewDb();
        await AddFavoriteAsync(db, 1);
        var old = new[] { Goal(10, "home", "A"), new MatchEvent(20, null, "home", MatchEventTypes.RedCard, "B", 2) };

        Assert.Empty(await ScanAsync(db, 60, "2H", 1, 0, old));
        Assert.Equal(["GOL! Kuzeyspor 1-1 Limangücü"], await ScanAsync(db, 61, "2H", 1, 1, [.. old, Goal(61, "away", "C")]));
        Assert.Equal("61' C", _sent[0].Message.Body);
    }

    [Fact]
    public async Task CancelledGoal_IsCorrected_AndLateEventsFallBackToTheMinute()
    {
        await using var db = NewDb();
        await AddFavoriteAsync(db, 1);
        await ScanAsync(db, 30, "1H", 0, 0);

        await ScanAsync(db, 31, "1H", 0, 1); // Skor geldi, olay henüz yok
        Assert.Equal("31'", Assert.Single(_sent).Message.Body);
        Assert.Equal(["Gol iptal: Kuzeyspor 0-0 Limangücü"], await ScanAsync(db, 33, "1H", 0, 0));
        Assert.Empty(await ScanAsync(db, 34, "1H", null, null)); // Skor gelmedi: değişiklik sayılmaz
    }

    [Fact]
    public async Task Preferences_DecideWhoGetsWhat_InTheirLanguage()
    {
        await using var db = NewDb();
        await AddFavoriteAsync(db, 1, "tr", u => { u.GoalNotificationsOff = true; u.HalfTimeNotificationsOn = true; });
        await AddFavoriteAsync(db, 2, "de", u => { u.RedCardNotificationsOff = true; u.FullTimeNotificationsOff = true; });
        await AddFavoriteAsync(db, 3, "en");
        await ScanAsync(db, 5, "1H", 0, 0);

        await ScanAsync(db, 20, "1H", 0, 1, Goal(20, "away", "C", MatchEventTypes.OwnGoal));
        Assert.Equal([("u2", "TOR! Kuzeyspor 0-1 Limangücü", "20' C (Eigentor)"), ("u3", "GOAL! Kuzeyspor 0-1 Limangücü", "20' C (own goal)")],
            _sent.Select(s => (s.User, s.Message.Title, s.Message.Body)).Order());

        await ScanAsync(db, 47, "HT", 0, 1, Goal(20, "away", "C"));
        Assert.Equal(("u1", "Devre arası: Kuzeyspor 0-1 Limangücü"), (Assert.Single(_sent).User, _sent[0].Message.Title));

        await ScanAsync(db, 50, "2H", 0, 1, Goal(20, "away", "C"), new MatchEvent(49, null, "home", MatchEventTypes.RedCard, "D", 4));
        Assert.Equal(["u1", "u3"], _sent.Select(s => s.User).Order());

        await ScanAsync(db, 110, "FT", 0, 1);
        Assert.Equal(["u1", "u3"], _sent.Select(s => s.User).Order());
    }

    [Theory]
    [InlineData("PST")]
    [InlineData("CANC")]
    [InlineData("ABD")]
    public async Task UnplayedMatch_ClosesSilently(string status)
    {
        await using var db = NewDb();
        await AddFavoriteAsync(db, 1);

        Assert.Empty(await ScanAsync(db, 5, status, null, null));
        Assert.NotNull((await db.MatchFavorites.SingleAsync()).FullTimeNotifiedAt);
    }

    [Fact]
    public async Task WhenTheBatchRequestFails_ScoreComesFromTheMatchItself()
    {
        await using var db = NewDb();
        await AddFavoriteAsync(db, 1);
        await ScanAsync(db, 30, "1H", 0, 0);
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetLiveSnapshotsAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("x"));
        odds.Setup(o => o.GetMatchAsync(900, It.IsAny<CancellationToken>())).ReturnsAsync(Match("1H", 1, 0, 31));

        Assert.Equal(["GOL! Kuzeyspor 1-0 Limangücü"], await ScanAsync(db, 31, odds.Object));
    }

    [Theory]
    [InlineData(true, "Tahmin tuttu: Kuzeyspor kazanır · 3/4 seçenek tuttu")]
    [InlineData(false, "Tahmin tutmadı: Kuzeyspor kazanır · 3/4 seçenek tuttu")]
    public void FullTime_ShowsTheForecastResult_OnlyIfMadeBeforeKickoff(bool hit, string expected)
    {
        var settlement = new MatchSettlementResponse(900, 2, 1, 1, 0, Kickoff.AddHours(-5), true, true, 1.5m, 1.1m, [], 3, 4,
            FullTime: new SettledOutcome("home", 55, hit, "2-1"));

        Assert.Equal(expected, LiveMatchNotifications.FullTime(Match("FT", 2, 1, 90), settlement, "tr").Body);
        Assert.Equal("Maç sona erdi.", LiveMatchNotifications.FullTime(Match("FT", 2, 1, 90), settlement with { BeforeKickoff = false }, "tr").Body);
        Assert.Equal("Penaltılarla bitti", LiveMatchNotifications.FullTime(Match("PEN", 1, 1, 120), null, "tr").Body);
    }

    [Theory]
    [InlineData("de-DE", "de")]
    [InlineData("EN", "en")]
    [InlineData("fr", "tr")]
    [InlineData(null, "tr")]
    public void Language_IsOneOfTheThree(string? language, string expected) => Assert.Equal(expected, PushLanguage.Normalize(language));

    [Fact]
    public void ParseLiveSnapshots_ReadsScoreAndEventsOfEachMatch()
    {
        using var doc = JsonDocument.Parse("""
            { "response": [ {
              "fixture": { "id": 900, "date": "2026-12-08T20:00:00+03:00", "status": { "short": "2H", "elapsed": 66 } },
              "league": { "id": 1, "name": "Lig", "country": "Ülke", "season": 2026, "round": "1" },
              "teams": { "home": { "id": 10, "name": "Kuzeyspor" }, "away": { "id": 20, "name": "Limangücü" } },
              "goals": { "home": 1, "away": 0 }, "score": { "halftime": { "home": 0, "away": 0 } },
              "events": [ { "time": { "elapsed": 66, "extra": null }, "team": { "id": 10, "name": "Kuzeyspor" }, "player": { "id": 7, "name": "M. Aydın" },
                "assist": { "id": null, "name": null }, "type": "Goal", "detail": "Penalty", "comments": null } ]
            } ] }
            """);

        var live = Assert.Single(ApiFootballOddsProvider.ParseLiveSnapshots(doc.RootElement));

        Assert.Equal((900, 1, 0), (live.Match.Id, live.Match.HomeGoals, live.Match.AwayGoals));
        Assert.Equal((MatchEventTypes.PenaltyGoal, "M. Aydın", "1-0"), (live.Events[0].Type, live.Events[0].Player, live.Events[0].Score));
    }
}
