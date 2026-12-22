using MatchForecast.Api.Services.Forecast;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Maç öncesi yenilemede tahmin değişti mi: maç sonu favorisi ya da onunla uyumlu en olası skor (ekrandakiyle aynı seçim).
public class ForecastChangeTests
{
    private static readonly MatchSummary Match = new(7, DateTimeOffset.Now, "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "NS");

    private static OutcomeProbabilities O(int home, int draw, int away, params ScoreChance[] scores) =>
        new(home, draw, away, 50, null, null, null, LikelyScores: scores);

    [Fact]
    public void FullTime_PicksFavourite_AndFirstScoreThatFitsIt()
    {
        var pick = ForecastChange.FullTime(O(52, 26, 22, new ScoreChance(1, 1, 12), new ScoreChance(2, 1, 10)));

        Assert.Equal(("home", 52, 2, 1), (pick.Side, pick.Percent, pick.Score!.Home, pick.Score.Away));
    }

    [Fact]
    public void Changed_WhenFavouriteOrScoreChanges_NotWhenOnlyPercentMoves()
    {
        var before = new PreviousForecast(DateTimeOffset.Now, O(52, 26, 22, new ScoreChance(2, 1, 10)));

        Assert.False(ForecastChange.Changed(before, O(48, 28, 24, new ScoreChance(2, 1, 9))));
        Assert.True(ForecastChange.Changed(before, O(48, 28, 24, new ScoreChance(1, 0, 11))));
        Assert.True(ForecastChange.Changed(before, O(30, 36, 34, new ScoreChance(1, 1, 13))));
    }

    [Fact]
    public void Message_DescribesTheChange_InUsersLanguage()
    {
        var before = new PreviousForecast(DateTimeOffset.Now, O(52, 26, 22, new ScoreChance(2, 1, 10)));
        var after = O(30, 36, 34, new ScoreChance(1, 1, 13));

        var tr = ForecastChange.Message(Match, before, after, "tr");
        var en = ForecastChange.Message(Match, before, after, "en");

        Assert.Equal("Galatasaray – Fenerbahçe: resmi 11'lerle tahmin değişti. Galatasaray kazanır 2-1 => Beraberlik 1-1.", tr.Body);
        Assert.Equal("Galatasaray – Fenerbahçe: forecast changed with the starting XIs. Galatasaray win 2-1 => Draw 1-1.", en.Body);
        Assert.Equal(("/#match/7", "match-7-forecast"), (tr.Url, tr.Tag));
    }
}