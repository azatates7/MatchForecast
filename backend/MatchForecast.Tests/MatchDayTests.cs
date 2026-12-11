using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Moq;

namespace MatchForecast.Tests;

// Gece yarısını geçen maçlar: dün akşam başlayıp süren maç bugünün listesinde de görünür, bitince düşer.
public class MatchDayTests
{
    private static readonly TimeSpan Ist = TimeSpan.FromHours(3);
    private static readonly DateOnly Yesterday = new(2026, 12, 8);
    private static readonly DateOnly Today = new(2026, 12, 9);
    private static readonly DateTimeOffset AfterMidnight = new(2026, 12, 9, 0, 40, 0, Ist);

    private static MatchSummary Match(int id, DateTimeOffset kickoff, string status) =>
        new(id, kickoff, "UEFA Champions League", "World", $"H{id}", $"A{id}", status);

    private static Mock<IOddsProvider> Odds(IReadOnlyList<MatchSummary> yesterday, IReadOnlyList<MatchSummary> today)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchesAsync(Yesterday, It.IsAny<CancellationToken>())).ReturnsAsync(yesterday);
        odds.Setup(o => o.GetMatchesAsync(Today, It.IsAny<CancellationToken>())).ReturnsAsync(today);

        return odds;
    }

    [Fact]
    public async Task LiveMatchFromLastNight_IsListedFirstInTodaysList()
    {
        var live = Match(1, new DateTimeOffset(2026, 12, 8, 23, 0, 0, Ist), "2H");
        var later = Match(2, new DateTimeOffset(2026, 12, 9, 20, 45, 0, Ist), "NS");
        var odds = Odds([live], [later]);

        var list = await MatchDay.WithCarryOverAsync(odds.Object, Today, CancellationToken.None, AfterMidnight);

        Assert.Equal(new[] { 1, 2 }, list.Select(m => m.Id));
    }

    [Fact]
    public async Task OutsideTheNightWindow_OrForAnotherDay_YesterdayIsNotAsked()
    {
        var odds = Odds([Match(1, new DateTimeOffset(2026, 12, 8, 23, 0, 0, Ist), "2H")], []);

        Assert.Empty(await MatchDay.CarriedOverAsync(odds.Object, Today, CancellationToken.None, new DateTimeOffset(2026, 12, 9, 7, 0, 0, Ist)));
        Assert.Empty(await MatchDay.CarriedOverAsync(odds.Object, Today.AddDays(1), CancellationToken.None, AfterMidnight));
        odds.Verify(o => o.GetMatchesAsync(Yesterday, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("2H", 23, true)]    // sürüyor
    [InlineData("HT", 23, true)]
    [InlineData("NS", 23, true)]    // başlama saati geçti, canlı veri henüz gelmedi (3 saat dolmadı)
    [InlineData("FT", 23, false)]   // bitti
    [InlineData("AET", 23, false)]
    [InlineData("NS", 20, false)]   // 20:00 "NS" ve 4 saat 40 dk geçti: takılı kalmış, canlı takibi yok
    public void IsCarriedOver(string status, int kickoffHour, bool expected)
    {
        var match = Match(1, new DateTimeOffset(2026, 12, 8, kickoffHour, 0, 0, Ist), status);
        Assert.Equal(expected, MatchDay.IsCarriedOver(match, AfterMidnight));
    }

    [Fact]
    public async Task WhenYesterdayCannotBeLoaded_TodaysListIsReturnedAsIs()
    {
        var today = Match(2, new DateTimeOffset(2026, 12, 9, 20, 45, 0, Ist), "NS");
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchesAsync(Yesterday, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("quota"));
        odds.Setup(o => o.GetMatchesAsync(Today, It.IsAny<CancellationToken>())).ReturnsAsync(new List<MatchSummary> { today });

        var list = await MatchDay.WithCarryOverAsync(odds.Object, Today, CancellationToken.None, AfterMidnight);

        Assert.Equal(new[] { 2 }, list.Select(m => m.Id));
    }
}