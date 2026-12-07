using System.Text;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Xunit;

namespace MatchForecast.Tests;

// Canlı puan durumu, puan tablosuna maç olayları ve API-Football istek kaydının hata okuması.
public class LiveStandingsTests
{
    private static StandingRow Row(int rank, int id, string team, int points, int gd, string? desc = null) =>
        new(rank, id, team, null, 10, 0, 0, 0, 10 + gd, 10, gd, points, null, desc);

    private static LeagueStandings Table() => new("Lig", null,
    [
        Row(1, 1, "A", 25, 10, "Champions League"),
        Row(2, 2, "B", 24, 8),
        Row(3, 3, "C", 23, 5),
        Row(4, 4, "D", 10, -20, "Relegation")
    ]);

    private static MatchSummary Live(int id, int home, string homeName, int away, string awayName, int hg, int ag, string status = "2H") =>
        new(id, DateTimeOffset.Now, "Lig", "X", homeName, awayName, status, Elapsed: 67, HomeGoals: hg, AwayGoals: ag, HomeTeamId: home, AwayTeamId: away);

    [Fact]
    public void ApplyLive_AddsLiveResults_AndReorders()
    {
        // C, A'yı 2-0 yeniyor: C 26 puanla zirveye, A 25 ile ikinci; bölge açıklaması sıraya ait kalır.
        var live = ApiFootballOddsProvider.ApplyLive(Table(), [Live(9, 3, "C", 1, "A", 2, 0), Live(8, 2, "B", 4, "D", 0, 0, "NS")]);

        Assert.True(live.Live);
        Assert.Equal(new[] { "C", "A", "B", "D" }, live.Rows.Select(r => r.Team));
        var c = live.Rows[0];
        Assert.Equal((1, 26, 11, 7, "2-0", "A", 67, 2), (c.Rank, c.Points, c.Played, c.GoalsDiff, c.LiveScore, c.LiveVs, c.LiveMinute!.Value, c.RankChange!.Value));
        Assert.Equal("Champions League", c.Description);
        Assert.Equal(("0-2", -1, 0), (live.Rows[1].LiveScore, live.Rows[1].RankChange!.Value, live.Rows[1].Win));
        Assert.Null(live.Rows[2].LiveScore); // başlamamış maç işlenmez
    }

    [Fact]
    public void ApplyLive_SameMatchTwice_AppliedOnce_FirstCopyWins()
    {
        // Seçili maç hem günün listesinden hem kendi kaydından gelir (GetStandings): bir kez işlenir, listedeki kopya esas.
        var live = ApiFootballOddsProvider.ApplyLive(Table(), [Live(9, 3, "C", 1, "A", 1, 0), Live(9, 3, "C", 1, "A", 0, 0)]);

        var c = live.Rows.Single(r => r.Team == "C");
        Assert.Equal((11, "1-0"), (c.Played, c.LiveScore));
    }

    [Fact]
    public void ApplyLive_NoLiveMatch_ReturnsSameTable()
    {
        var table = Table();
        Assert.Same(table, ApiFootballOddsProvider.ApplyLive(table, [Live(9, 3, "C", 1, "A", 0, 0, "FT")]));
    }

    [Fact]
    public void ApplyEvents_MarksSubstitutionsAndRedCards()
    {
        var ratings = new MatchPlayerRatings(
            [new PlayerRating(1, "Starter", null, null, 8, 64, 6.8, false, false, 0, 0), new PlayerRating(2, "Sub", null, null, 17, 26, 7.0, true, false, 0, 0)],
            [new PlayerRating(3, "Defender", null, null, 4, 55, 5.1, false, false, 0, 0)]);
        MatchEvent[] events =
        [
            new(64, null, "home", MatchEventTypes.Substitution, "Sub", 2, "Starter", 1),
            new(55, null, "away", MatchEventTypes.RedCard, "Defender", 3)
        ];

        var r = ApiFootballOddsProvider.ApplyEvents(ratings, events);

        Assert.Equal((64, (int?)null), (r.Home[0].SubbedOff!.Value, r.Home[0].SubbedOn));
        Assert.Equal(64, r.Home[1].SubbedOn);
        Assert.True(r.Away[0].SentOff);
    }

    [Theory]
    [InlineData("""{"get":"fixtures","errors":[],"results":1}""", null)]
    [InlineData("""{"errors": {}, "response": []}""", null)]
    [InlineData("""{"errors":{"requests":"You have reached the request limit for the day"},"response":[]}""", """{"requests":"You have reached the request limit for the day"}""")]
    [InlineData("""{"response":[]}""", null)]
    public void ErrorsOf_ReadsTopLevelErrors(string body, string? expected) =>
        Assert.Equal(expected, ApiFootballRequestLog.ErrorsOf(Encoding.UTF8.GetBytes(body)));
}