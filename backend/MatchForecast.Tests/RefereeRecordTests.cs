using System.Text.Json;
using MatchForecast.Api.Services.Referees;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Moq;

namespace MatchForecast.Tests;

// Hakemin sezon maçlarından maç türüne göre özet (derbi / zirve, büyük – küçük, küçük – küçük) ve API-Football ayrıştırması.
public class RefereeRecordTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 12, 12, 20, 0, 0, TimeSpan.FromHours(3));

    // 18 takımlı lig: takım numarası = sıra (1-4 büyük, 10-18 küçük).
    private static readonly LeagueStandings Standings = new("Süper Lig", null,
        Enumerable.Range(1, 18).Select(i => new StandingRow(i, i, $"T{i}", null, 15, 0, 0, 0, 0, 0, 0, 0, null, null)).ToList());

    private static readonly MatchSummary Match = new(100, Kickoff, "Süper Lig", "Turkey", "T1", "T15", "NS",
        Referee: "Fatih Tokail", HomeTeamId: 1, AwayTeamId: 15, LeagueId: 203, Season: 2026);

    private static RefereeFixture Fixture(int id, int home, int away, int homeGoals, int awayGoals, string referee = "F. Tokail") =>
        new(id, Kickoff.AddDays(-id), referee, home, $"T{home}", away, $"T{away}", homeGoals, awayGoals);

    [Fact]
    public void Build_SplitsByCategory_FromTheStrongerTeamsView()
    {
        var fixtures = new[]
        {
            Fixture(1, 2, 3, 1, 1),   // zirve
            Fixture(2, 16, 1, 0, 2),  // büyük – küçük: üst sıradaki (deplasman) kazandı
            Fixture(3, 4, 12, 1, 0),  // büyük – küçük
            Fixture(4, 11, 17, 2, 2), // küçük – küçük
            Fixture(5, 6, 8, 3, 1),   // orta sıra: yalnızca tümü
        };
        var discipline = new[]
        {
            new FixtureDiscipline(2, HomeYellow: 3, AwayYellow: 1, HomeRed: 0, AwayRed: 0, HomePenalties: 0, AwayPenalties: 1),
            new FixtureDiscipline(3, HomeYellow: 2, AwayYellow: 4, HomeRed: 1, AwayRed: 0, HomePenalties: 1, AwayPenalties: 0),
        };

        var record = RefereeRecordBuilder.Build(Match, "Fatih Tokail", fixtures, discipline, Standings)!;

        Assert.Equal(RefereeCategories.BigVsSmall, record.MatchCategory);
        Assert.Equal([RefereeCategories.All, RefereeCategories.TopClash, RefereeCategories.BigVsSmall, RefereeCategories.SmallVsSmall],
            record.Categories.Select(c => c.Category));
        Assert.Equal(5, record.Categories[0].Matches);

        var bigSmall = record.Categories.Single(c => c.Category == RefereeCategories.BigVsSmall);
        Assert.Equal(2, bigSmall.Matches);
        Assert.Equal((2, 0, 0), (bigSmall.StrongerWins, bigSmall.StrongerDraws, bigSmall.StrongerLosses));
        // Üst sıradaki: 1 (maç 2, deplasman) + 2 (maç 3, ev) sarı; alttaki: 3 + 4.
        Assert.Equal(1.5, bigSmall.StrongerYellowPerMatch);
        Assert.Equal(3.5, bigSmall.WeakerYellowPerMatch);
        Assert.Equal((2, 0), (bigSmall.StrongerPenalties, bigSmall.WeakerPenalties));
        Assert.Equal(5.0, bigSmall.YellowPerMatch);
        Assert.Equal(0.5, bigSmall.RedPerMatch);

        // Olayı olmayan türde kart / penaltı yok.
        var top = record.Categories.Single(c => c.Category == RefereeCategories.TopClash);
        Assert.Null(top.YellowPerMatch);
        Assert.Null(top.StrongerPenalties);
        Assert.Equal(1, top.StrongerDraws);
    }

    [Fact]
    public void Build_WithoutStandings_GivesOnlyAll()
    {
        var record = RefereeRecordBuilder.Build(Match, "Fatih Tokail", [Fixture(1, 2, 3, 1, 0)], [], null)!;

        Assert.Null(record.MatchCategory);
        Assert.Single(record.Categories);
        Assert.Equal(1.0, record.Categories[0].GoalsPerMatch);
    }

    [Theory]
    [InlineData("Fatih Tokail", "F. Tokail", true)]
    [InlineData("Halil Umut Meler", "H. Meler", true)]
    [InlineData("Ali Şansalan", "Ali Sansalan", true)]
    [InlineData("Fatih Tokail", "Mehmet Tokail", false)]
    [InlineData("Fatih Tokail", "Fatih Kara", false)]
    public void SameReferee_NeedsSurnameAndInitial(string a, string b, bool same) =>
        Assert.Equal(same, RefereeRecordBuilder.SameReferee(a, b));

    [Fact]
    public async Task LoadAsync_UsesOnlyThisRefereesEarlierMatches()
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetSeasonFixturesAsync(203, 2026, It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            Fixture(1, 2, 3, 1, 1),
            Fixture(2, 5, 6, 0, 0, "Arda Kardeşler"),
            new RefereeFixture(100, Kickoff, "F. Tokail", 1, "T1", 15, "T15", null, null),
        ]);
        IReadOnlyList<int>? asked = null;
        odds.Setup(o => o.GetFixtureDisciplineAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<CancellationToken>()))
            .Callback<IReadOnlyList<int>, CancellationToken>((ids, _) => asked = ids)
            .ReturnsAsync([]);

        var record = await RefereeRecordBuilder.LoadAsync(odds.Object, Match, Standings, CancellationToken.None);

        Assert.Equal(1, record!.Categories[0].Matches);
        Assert.Equal([1], asked!);
        Assert.Null(await RefereeRecordBuilder.LoadAsync(odds.Object, Match with { Referee = null }, Standings, CancellationToken.None));
    }

    [Fact]
    public void ParseDiscipline_CountsCardsAndPenaltiesBySide_WithoutShootout()
    {
        using var doc = JsonDocument.Parse("""
            { "response": [ {
              "fixture": { "id": 9 },
              "teams": { "home": { "id": 1 }, "away": { "id": 2 } },
              "events": [
                { "team": { "id": 1 }, "type": "Card", "detail": "Yellow Card", "comments": null },
                { "team": { "id": 2 }, "type": "Card", "detail": "Yellow Card", "comments": null },
                { "team": { "id": 2 }, "type": "Card", "detail": "Second Yellow card", "comments": null },
                { "team": { "id": 1 }, "type": "Goal", "detail": "Penalty", "comments": null },
                { "team": { "id": 2 }, "type": "Goal", "detail": "Missed Penalty", "comments": null },
                { "team": { "id": 2 }, "type": "Goal", "detail": "Penalty", "comments": "Penalty Shootout" }
              ] },
              { "fixture": { "id": 10 }, "teams": { "home": { "id": 3 }, "away": { "id": 4 } }, "events": [] } ] }
            """);

        var result = ApiFootballOddsProvider.ParseDiscipline(doc.RootElement);

        Assert.Equal([new FixtureDiscipline(9, 1, 1, 0, 1, 1, 1)], result);
    }

    [Fact]
    public void ParseSeasonFixtures_StripsRefereeCountry()
    {
        using var doc = JsonDocument.Parse("""
            { "response": [ {
              "fixture": { "id": 5, "date": "2026-11-30T19:00:00+03:00", "referee": "Fatih Tokail, Turkey" },
              "teams": { "home": { "id": 1, "name": "Galatasaray" }, "away": { "id": 2, "name": "Eyüpspor" } },
              "goals": { "home": 3, "away": 0 } } ] }
            """);

        var f = Assert.Single(ApiFootballOddsProvider.ParseSeasonFixtures(doc.RootElement));

        Assert.Equal(("Fatih Tokail", 1, 2, 3, 0), (f.Referee, f.HomeTeamId, f.AwayTeamId, f.HomeGoals, f.AwayGoals));
    }
}