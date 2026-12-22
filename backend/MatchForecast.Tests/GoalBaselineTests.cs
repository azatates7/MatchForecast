using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Veriye dayalı gol beklentisi (puan durumu) ve modelin değerinin buna bağlanması.
public class GoalBaselineTests
{
    private static readonly ForecastOptions Options = new() { GoalBaselineShrinkMatches = 0, GoalBaselineMinLeagueMatches = 4 };
    private static readonly MatchSummary Match = new(1, DateTimeOffset.Now, "Süper Lig", "Turkey", "Ev", "Dep", "NS", HomeTeamId: 10, AwayTeamId: 20);

    // İki takımlı küçük lig: iç sahada maç başı 1,5 gol, deplasmanda 1,0 gol (4'er maç).
    private static LeagueStandings Standings(int played = 2) => new("Süper Lig", null,
    [
        Row(10, "Ev", new VenueRecord(played, 4 * played / 2, 1 * played / 2), new VenueRecord(played, 2 * played / 2, 2 * played / 2)),
        Row(20, "Dep", new VenueRecord(played, 2 * played / 2, 3 * played / 2), new VenueRecord(played, 2 * played / 2, 4 * played / 2))
    ]);

    private static StandingRow Row(int id, string name, VenueRecord home, VenueRecord away) =>
        new(1, id, name, null, home.Played + away.Played, 0, 0, 0, 0, 0, 0, 0, null, null, Home: home, Away: away);

    [Fact]
    public void From_UsesHomeAndAwayRates_RelativeToLeague()
    {
        var b = GoalBaseline.From(Standings(), Match, Options)!;

        // LH = (4 + 2) / 4 = 1,5; LA = (2 + 2) / 4 = 1,0
        Assert.Equal((1.5, 1.0), (b.LeagueHome, b.LeagueAway));
        // Ev: 1,5 × (2,0 / 1,5) × (dep. deplasmanda yediği 2,0 / 1,5) = 2,67
        Assert.Equal(2.67, b.Home);
        // Dep: 1,0 × (1,0 / 1,0) × (ev iç sahada yediği 0,5 / 1,0) = 0,5
        Assert.Equal(0.5, b.Away);
    }

    [Fact]
    public void From_ShrinksTowardsLeagueAverage_WithFewMatches_AndNeedsEnoughLeagueMatches()
    {
        var shrunk = GoalBaseline.From(Standings(), Match, new ForecastOptions { GoalBaselineShrinkMatches = 1000, GoalBaselineMinLeagueMatches = 4 })!;

        Assert.Equal(1.5, shrunk.Home, 1);
        Assert.Null(GoalBaseline.From(Standings(), Match, new ForecastOptions { GoalBaselineMinLeagueMatches = 20 }));
        Assert.Null(GoalBaseline.From(null, Match, Options));
    }

    [Fact]
    public void Anchor_ClampsModelGoals_AndScalesFirstHalf()
    {
        var baseline = new GoalBaseline(2.0, 1.0, 1.5, 1.1, 100);
        var ai = new AiStatsResponse("", "", new AiMetric(3.0, "a"), new AiMetric(1.1, "b"), new AiMetric(1.64, "c"), null, null, null);

        var anchored = baseline.Anchor(ai, 0.2);

        Assert.Equal(2.4, anchored.HomeGoals!.Expected);  // 3,0 => en fazla 2,0 × 1,2
        Assert.Equal(1.1, anchored.AwayGoals!.Expected);  // Aralıkta, değişmez
        Assert.Equal(1.4, anchored.FirstHalfGoals!.Expected); // 1,64 × 3,5 / 4,1
        Assert.Equal("a", anchored.HomeGoals.Reasoning);
    }
}