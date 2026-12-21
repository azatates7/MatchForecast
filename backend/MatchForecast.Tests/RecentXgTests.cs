using System.Text.Json;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Xunit;

namespace MatchForecast.Tests;

// Son 5 maçın xG ortalaması: pencere, eksik veri ve ayrıştırma.
public class RecentXgTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 20, 0, 0, TimeSpan.FromHours(3));

    private static TeamRecentMatch Played(int fixtureId, int daysAgo) => new(Now.AddDays(-daysAgo), "Lig", "W", fixtureId);

    private static Func<int, Task<MatchXg?>> Load(Dictionary<int, MatchXg?> data, List<int>? asked = null) => id =>
    {
        asked?.Add(id);

        return Task.FromResult(data.GetValueOrDefault(id));
    };

    [Fact]
    public async Task Average_UsesLatestFiveMatchesBeforeKickoff_AndBothSides()
    {
        // Takım 7: 1..6 numaralı maçlar (1 en yeni); 6. maç pencere dışı. Takım bazen ev, bazen deplasman.
        var recent = Enumerable.Range(1, 6).Select(i => Played(i, i)).Append(Played(99, -3)).ToList(); // 99: gelecekte, sayılmaz
        var data = new Dictionary<int, MatchXg?>
        {
            [1] = new(7, 2.0, 8, 1.0), [2] = new(8, 0.5, 7, 1.5), [3] = new(7, 1.0, 9, 1.0),
            [4] = new(9, 2.0, 7, 2.0), [5] = new(7, 1.5, 8, 0.5), [6] = new(7, 9.0, 8, 9.0)
        };
        var asked = new List<int>();

        var result = await RecentXg.AverageAsync(7, Now, recent, Load(data, asked));

        Assert.Equal([1, 2, 3, 4, 5], asked);
        Assert.Equal(new RecentXg.Result(1.6, 1.0, 5), result);
    }

    [Fact]
    public async Task Average_SkipsMatchesWithoutXg_AndReturnsNullBelowMinimum()
    {
        var recent = Enumerable.Range(1, 5).Select(i => Played(i, i)).ToList();
        var some = new Dictionary<int, MatchXg?> { [1] = new(7, 1.0, 8, 1.0), [2] = new(7, null, 8, null), [3] = new(7, 2.0, 8, 0.0) };

        Assert.Null(await RecentXg.AverageAsync(7, Now, recent, Load(some)));

        some[4] = new(8, 1.0, 7, 3.0);
        var result = await RecentXg.AverageAsync(7, Now, recent, Load(some));
        Assert.Equal(new RecentXg.Result(2.0, 0.67, 3), result);
        Assert.Null(await RecentXg.AverageAsync(7, Now, [], Load(some)));
    }

    [Fact]
    public void ParseMatchXg_ReadsBothTeams_AndNullWhenFieldMissing()
    {
        using var doc = JsonDocument.Parse("""
            {"response":[
              {"team":{"id":7},"statistics":[{"type":"expected_goals","value":"1.84"},{"type":"Total Shots","value":10}]},
              {"team":{"id":8},"statistics":[{"type":"Total Shots","value":4}]}]}
            """);

        var xg = ApiFootballOddsProvider.ParseMatchXg(doc.RootElement);

        Assert.Equal(new MatchXg(7, 1.84, 8, null), xg);
        using var empty = JsonDocument.Parse("""{"response":[]}""");
        Assert.Null(ApiFootballOddsProvider.ParseMatchXg(empty.RootElement));
    }
}