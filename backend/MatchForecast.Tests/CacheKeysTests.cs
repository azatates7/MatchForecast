using MatchForecast.Infrastructure.Redis;

namespace MatchForecast.Tests;

// Anahtarlar tek yerde (CacheKeys): farklı veri türleri aynı anahtara düşmemeli, biçim deploy'lar arasında sabit kalmalı.
public class CacheKeysTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 12, 7, 20, 0, 0, TimeSpan.FromHours(3));

    private static string[] All() =>
    [
        CacheKeys.Fixtures(new DateOnly(2026, 12, 7)), CacheKeys.Fixture(1), CacheKeys.Odds(1), CacheKeys.Squad(1), CacheKeys.Coach(1),
        CacheKeys.Lineups(1), CacheKeys.Injuries(1), CacheKeys.TeamRecent(1), CacheKeys.HeadToHead(1, 2), CacheKeys.Statistics(1), CacheKeys.Events(1), CacheKeys.PlayerRatings(1),
        CacheKeys.PlayerNames(1, 2026), CacheKeys.Standings(1, 2026), CacheKeys.Weather(1, Kickoff), CacheKeys.WeatherGeo("İstanbul", "Turkey"),
        CacheKeys.RefereePhoto("Ali"), CacheKeys.Forecast(1), CacheKeys.AbsencesPreliminary(1), CacheKeys.AbsencesMatchDay(1),
        CacheKeys.HomeAccuracy, CacheKeys.MatchOverrides, CacheKeys.AskAnswer("a"), CacheKeys.ForecastLock(1), CacheKeys.DailyForecastHistory, CacheKeys.DailyForecastLegacyLastRun,
        CacheKeys.DailyForecastRunning, CacheKeys.PreMatchRunning, CacheKeys.PreMatchDone(1), CacheKeys.FeaturedOutcome(1), CacheKeys.FavoriteNotifyRunning, CacheKeys.HalfTimeRunning,
        CacheKeys.HalfTimeDone(1), CacheKeys.ApiFootballQuota, CacheKeys.ApiFootballQuotaWarned(Kickoff, "low"),
        CacheKeys.KafkaDlqReplayed(0, 1), CacheKeys.KafkaDlqDismissed(0, 1)
    ];

    [Fact]
    public void Keys_AreDistinct()
    {
        var keys = All();
        Assert.Equal(keys.Length, keys.Distinct().Count());
    }

    // Biçim değişirse var olan önbellek / iş durumu okunamaz: değişiklik bilinçli olmalı (sürüm artırımı dahil).
    [Fact]
    public void Keys_KeepTheirFormat()
    {
        Assert.Equal("fixtures:2026-12-07", CacheKeys.Fixtures(new DateOnly(2026, 12, 7)));
        Assert.Equal("forecast:v6:5", CacheKeys.Forecast(5));
        Assert.Equal("absences:v1:pre:5", CacheKeys.AbsencesPreliminary(5));
        Assert.Equal("weather:v1:5:2026120717", CacheKeys.Weather(5, Kickoff.ToUniversalTime()));
        Assert.Equal("apifootball:quota:warned:2026-12-07:low", CacheKeys.ApiFootballQuotaWarned(Kickoff, "low"));
        Assert.Equal("jobs:pre-match:running", CacheKeys.PreMatchRunning);
    }
}