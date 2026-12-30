using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Fixtures;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.AI;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Email;
using MatchForecast.Infrastructure.FootballSource;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MatchForecast.Tests;

// Haftalık fikstür dosyası: hangi maçlar saklanır, alınamayan gün, kota sınırı ve yenileme zamanı.
public sealed class FixtureCalendarTests : IDisposable
{
    private const int DaysAhead = 5;
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"mf-calendar-{Guid.NewGuid():N}", "fixtures.json");
    private readonly Mock<IOddsProvider> _odds = new();
    private readonly InMemoryRedisCacheService _cache = new();
    private readonly AppDbContext _db = new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private readonly FixtureCalendarStore _store;
    private readonly ApiFootballQuotaTracker _quota;
    private readonly FixtureCalendarUpdater _updater;

    public FixtureCalendarTests()
    {
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(e => e.ContentRootPath).Returns(Path.GetTempPath());
        var options = Microsoft.Extensions.Options.Options.Create(new FixtureCalendarOptions { Path = _path, DaysAhead = DaysAhead, DelayMs = 0, MinRemainingQuota = 10 });
        _store = new FixtureCalendarStore(options, environment.Object, NullLogger<FixtureCalendarStore>.Instance);
        _quota = new ApiFootballQuotaTracker(_cache, Mock.Of<IEmailSender>(), Microsoft.Extensions.Options.Options.Create(new OddsProviderOptions()),
            Microsoft.Extensions.Options.Options.Create(new SmtpOptions { Enabled = false }), environment.Object, NullLogger<ApiFootballQuotaTracker>.Instance);
        _updater = new FixtureCalendarUpdater(_odds.Object, _store, _quota, new FootballSources(Microsoft.Extensions.Options.Options.Create(new OddsProviderOptions())), _db, options, NullLogger<FixtureCalendarUpdater>.Instance, TimeProvider.System);
        _odds.Setup(o => o.GetDayFixturesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateOnly d, CancellationToken _) => [Match(d.DayNumber, d)]);
    }

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(Path.GetDirectoryName(_path)))
            Directory.Delete(Path.GetDirectoryName(_path)!, recursive: true);
    }

    private static DateOnly Day(int offset) => IstanbulTime.Today.AddDays(offset);

    private static MatchSummary Match(int id, DateOnly day, string league = "Süper Lig", string country = "Turkey", string status = "NS", int homeId = 1) =>
        new(id, IstanbulTime.FromLocal(day.ToDateTime(new TimeOnly(20, 0))), league, country, "Göztepe", "Rizespor", status, HomeTeamId: homeId, AwayTeamId: 2);

    [Fact]
    public async Task Update_KeepsPopularLeaguesAndTeams_FromDayAfterTomorrow()
    {
        _db.PopularTeams.Add(new PopularTeam { TeamId = 77, Name = "Al-Nassr" });
        await _db.SaveChangesAsync();
        _odds.Setup(o => o.GetDayFixturesAsync(Day(3), It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            Match(1, Day(3)), Match(2, Day(3), "Premier League", "Ethiopia"), Match(3, Day(3), "Pro League", "Saudi-Arabia", homeId: 77), Match(4, Day(3), status: "PST")
        ]);

        var calendar = (await _updater.UpdateAsync(CancellationToken.None))!;

        Assert.Equal((Day(2), Day(DaysAhead)), (calendar.From, calendar.To));
        Assert.Equal([1, 3], calendar.Matches.Where(m => IstanbulTime.LocalDate(m.Kickoff) == Day(3)).Select(m => m.Id));
        Assert.Empty(calendar.MissingDays);
        _odds.Verify(o => o.GetDayFixturesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Exactly(DaysAhead - 1));
        // Dosyadan okunan, yazılanla aynıdır.
        Assert.Equal(calendar.Matches, _store.Read()!.Matches);
    }

    [Fact]
    public async Task Update_KeepsOldMatchesOfFailedDay_ButNotMovedOnes()
    {
        _store.Write(new FixtureCalendar(DateTimeOffset.UtcNow.AddDays(-7), Day(-5), Day(4), [], [Match(10, Day(3)), Match(11, Day(3)), Match(12, Day(4))]));
        _odds.Setup(o => o.GetDayFixturesAsync(Day(3), It.IsAny<CancellationToken>())).ThrowsAsync(new ForecastException("HTTP 500"));
        _odds.Setup(o => o.GetDayFixturesAsync(Day(4), It.IsAny<CancellationToken>())).ReturnsAsync([Match(11, Day(4))]);

        var calendar = (await _updater.UpdateAsync(CancellationToken.None))!;

        Assert.Equal([Day(3)], calendar.MissingDays);
        Assert.Contains(calendar.Matches, m => m.Id == 10);
        Assert.Equal(Day(4), IstanbulTime.LocalDate(Assert.Single(calendar.Matches, m => m.Id == 11).Kickoff));
        Assert.DoesNotContain(calendar.Matches, m => m.Id == 12);
    }

    [Fact]
    public async Task Update_StopsAfterTwoFailuresInARow_AndLeavesFileUntouched()
    {
        _odds.Setup(o => o.GetDayFixturesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ThrowsAsync(new ForecastException("plan", 400));

        Assert.Null(await _updater.UpdateAsync(CancellationToken.None));
        Assert.False(File.Exists(_path));
        _odds.Verify(o => o.GetDayFixturesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Update_LeavesQuotaForLiveMatches()
    {
        await _quota.RecordAsync(100, 10, DateTimeOffset.UtcNow);

        Assert.Null(await _updater.UpdateAsync(CancellationToken.None));
        _odds.Verify(o => o.GetDayFixturesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Read_BrokenFile_IsTreatedAsMissing()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, "{");

        Assert.Null(_store.Read());
    }

    [Theory]
    [InlineData(null, false, 15, null, true)]   // Dosya yok: hemen
    [InlineData(null, false, 15, 5, false)]     // Az önce denendi
    [InlineData(6 * 24, false, 4, null, false)]
    [InlineData(7 * 24, false, 4, null, true)]
    [InlineData(7 * 24, false, 15, null, false)] // Gündüz beklenir
    [InlineData(8 * 24, false, 15, null, true)]  // Gece kaçtı
    [InlineData(24, true, 4, null, true)]        // Eksik gün ertesi gece tamamlanır
    [InlineData(10, true, 4, null, false)]
    public void IsDue_WeeklyAtNight(int? ageHours, bool missingDay, int hour, int? lastAttemptHours, bool expected)
    {
        var now = new DateTimeOffset(2026, 12, 22, hour, 0, 0, TimeSpan.FromHours(3));
        var calendar = ageHours is { } age ? new FixtureCalendar(now.AddHours(-age), default, default, missingDay ? [new DateOnly(2026, 12, 25)] : [], []) : null;

        Assert.Equal(expected, FixtureCalendarWorker.IsDue(calendar, now, 7, lastAttemptHours is { } h ? now.AddHours(-h) : null));
    }
}
