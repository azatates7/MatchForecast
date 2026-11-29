using MatchForecast.Api.Services.ApiFootball;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;
using Xunit;

namespace MatchForecast.Tests;

// Gece maç analizinin kapsamı: tüm Süper Lig maçları + popüler liglerden (ülke + lig adı) ilk N maç.
public class DailyForecastJobTests
{
    private static readonly DateTimeOffset Day = new(2026, 11, 30, 0, 0, 0, TimeSpan.FromHours(3));

    private static MatchSummary Match(int id, string league, string country, int hour = 20, string status = "NS") =>
        new(id, Day.AddHours(hour), league, country, $"Ev {id}", $"Dep {id}", status);

    private static MatchSummary SuperLig(int id, int hour = 20, string status = "NS") => Match(id, "Süper Lig", "Turkey", hour, status);

    [Fact]
    public void SelectTargets_TakesAllSuperLig_ThenPopularLeaguesByRank()
    {
        var all = new[]
        {
            Match(10, "Serie A", "Italy", hour: 18),
            SuperLig(1, hour: 20),
            Match(11, "UEFA Champions League", "World", hour: 22),
            SuperLig(2, hour: 17),
            Match(12, "Premier League", "England", hour: 16),
            Match(13, "La Liga", "Spain", hour: 21),
        };

        var targets = DailyForecastJob.SelectTargets(all, popularCount: 3);

        // Süper Lig saat sırasıyla; popülerler lig sırasıyla: Şampiyonlar Ligi, Premier League, La Liga (Serie A kontenjana girmez).
        Assert.Equal(new[] { 2, 1, 11, 12, 13 }, targets.Select(m => m.Id));
    }

    [Fact]
    public void SelectTargets_IgnoresSameNamedLeaguesInOtherCountries()
    {
        var all = new[]
        {
            Match(20, "Premier League", "Armenia"),
            Match(21, "Premier League", "Ethiopia"),
            Match(22, "Ligue 1", "Algeria"),
            Match(23, "Serie A", "Brazil"),
            Match(24, "Premier League", "England"),
        };

        var targets = DailyForecastJob.SelectTargets(all, popularCount: 10);

        // Popüler ligde yeterli maç yoksa liste kısa kalır; düşük popülerlikteki liglerle tamamlanmaz.
        Assert.Equal(new[] { 24 }, targets.Select(m => m.Id));
    }

    [Fact]
    public void SelectTargets_SkipsStartedMatches()
    {
        var all = new[] { SuperLig(1, status: "1H"), SuperLig(2), Match(10, "Bundesliga", "Germany", status: "HT"), Match(11, "Bundesliga", "Germany") };

        var targets = DailyForecastJob.SelectTargets(all, popularCount: 10);

        Assert.Equal(new[] { 2, 11 }, targets.Select(m => m.Id));
    }

    [Theory]
    [InlineData("England", "Premier League", 2)]
    [InlineData("Armenia", "Premier League", null)]
    [InlineData("World", "UEFA Champions League", 1)]
    [InlineData("Turkey", "Süper Lig", 0)]
    [InlineData("Kosovo", "Superliga", null)]
    public void PopularLeagues_UsesCountryAndLeague(string country, string league, int? expected)
    {
        Assert.Equal(expected, PopularLeagues.Rank(Match(1, league, country)));
    }
}