using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;
using Xunit;

namespace MatchForecast.Tests;

// Maç öncesi yenilemede oran hareketi: ilk oran korunur, küçük değişim yazılmaz.
public class OddsMovementTests
{
    private static readonly DateTimeOffset Night = new(2026, 12, 20, 0, 15, 0, TimeSpan.FromHours(3));

    private static MarketComparison Market(double home, double draw, IReadOnlyList<OddsMove>? movement = null) =>
        new(10, 50, [new MarketLine("home", 50, 48, 49, home), new MarketLine("draw", 25, 26, 25, draw)], movement);

    [Fact]
    public void Apply_RecordsMove_AndSkipsTinyChange()
    {
        var result = OddsMovement.Apply(Market(1.95, 3.41), Market(2.10, 3.40), Night);

        var move = Assert.Single(result!.Movement!);
        Assert.Equal(("home", 2.10, 1.95, Night), (move.Key, move.From, move.To, move.FromAt));
    }

    [Fact]
    public void Apply_KeepsFirstOdd_WhenPreviousAlreadyHasMovement()
    {
        var previous = Market(1.95, 3.40, [new OddsMove("home", 2.10, 1.95, Night)]);

        var result = OddsMovement.Apply(Market(1.85, 3.40), previous, Night.AddHours(20));

        var move = Assert.Single(result!.Movement!);
        Assert.Equal((2.10, 1.85, Night), (move.From, move.To, move.FromAt));
    }

    [Fact]
    public void Apply_ReturnsCurrent_WhenNoPreviousOrNoChange()
    {
        Assert.Null(OddsMovement.Apply(null, Market(2, 3), Night));
        var same = Market(2.0, 3.0);
        Assert.Null(OddsMovement.Apply(same, Market(2.0, 3.0), Night)!.Movement);
    }
}