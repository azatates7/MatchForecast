using System.Text.Json;
using MatchForecast.Api.Services.Referees;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;
using Moq;

namespace MatchForecast.Tests;

// Hakemin sezon maçlarından takım gücüne göre özet (büyük maç, güçlü – zayıf ...), takım gücü (TeamStrength) ve API-Football ayrıştırması.
public class RefereeRecordTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 12, 12, 20, 0, 0, TimeSpan.FromHours(3));

    // 18 takımlı Süper Lig: sıra i'nin puanı 40 - 2i; 16-18 küme düşme hattında (8 puan), 15. (10 puan) hattın 2 puan üstünde.
    private static readonly string[] Names =
        ["Galatasaray", "Fenerbahçe", "Samsunspor", "T4", "T5", "T6", "Trabzonspor", "T8", "T9", "T10", "T11", "T12", "T13", "T14", "T15", "T16", "T17", "T18"];

    private static readonly LeagueStandings Standings = new("Süper Lig", null,
        Enumerable.Range(1, 18)
            .Select(i => new StandingRow(i, i, Names[i - 1], null, 15, 0, 0, 0, 0, 0, 0, 40 - 2 * i, null, i >= 16 ? "Relegation - 1. Lig" : null))
            .ToList());

    private static readonly MatchSummary Match = new(100, Kickoff, "Süper Lig", "Turkey", "Galatasaray", "T15", "NS",
        Referee: "Fatih Tokail", HomeTeamId: 1, AwayTeamId: 15, LeagueId: 203, Season: 2026);

    private static RefereeFixture Fixture(int id, int home, int away, int homeGoals, int awayGoals, string referee = "F. Tokail") =>
        new(id, Kickoff.AddDays(-id), referee, home, Names[home - 1], away, Names[away - 1], homeGoals, awayGoals);

    [Fact]
    public void Build_SplitsByStrength_FromTheStrongerTeamsView()
    {
        var fixtures = new[]
        {
            Fixture(1, 1, 2, 1, 1),   // Büyük maç
            Fixture(2, 16, 1, 0, 2),  // Güçlü – zayıf: üst takım (deplasman) kazandı
            Fixture(3, 7, 15, 1, 0),  // Güçlü (listede, 7. sırada) – zayıf (hattın 2 puan üstünde)
            Fixture(4, 17, 18, 2, 2), // Zayıf – zayıf
            Fixture(5, 5, 8, 3, 1),   // Orta – orta
        };
        var discipline = new[]
        {
            new FixtureDiscipline(2, HomeYellow: 3, AwayYellow: 1, HomeRed: 0, AwayRed: 0, HomePenalties: 0, AwayPenalties: 1),
            new FixtureDiscipline(3, HomeYellow: 2, AwayYellow: 4, HomeRed: 1, AwayRed: 0, HomePenalties: 1, AwayPenalties: 0),
        };

        var record = RefereeRecordBuilder.Build(Match, "Fatih Tokail", fixtures, discipline, Standings)!;

        Assert.Equal(RefereeCategories.StrongVsWeak, record.MatchCategory);
        Assert.Equal(
            [RefereeCategories.All, RefereeCategories.BigMatch, RefereeCategories.StrongVsWeak, RefereeCategories.AverageVsAverage, RefereeCategories.WeakVsWeak],
            record.Categories.Select(c => c.Category));
        Assert.Equal(5, record.Categories[0].Matches);

        var strongWeak = record.Categories.Single(c => c.Category == RefereeCategories.StrongVsWeak);
        Assert.Equal(2, strongWeak.Matches);
        Assert.Equal((2, 0, 0), (strongWeak.StrongerWins, strongWeak.StrongerDraws, strongWeak.StrongerLosses));
        // Üst takım: 1 (maç 2, deplasman) + 2 (maç 3, ev) sarı; alt takım: 3 + 4.
        Assert.Equal(1.5, strongWeak.StrongerYellowPerMatch);
        Assert.Equal(3.5, strongWeak.WeakerYellowPerMatch);
        Assert.Equal((2, 0), (strongWeak.StrongerPenalties, strongWeak.WeakerPenalties));
        Assert.Equal(5.0, strongWeak.YellowPerMatch);
        Assert.Equal(0.5, strongWeak.RedPerMatch);

        // Ev sahibi / deplasman: güçten bağımsız (maç 2 deplasman, maç 3 ev sahibi kazandı); sarı kart ev 3 + 2, deplasman 1 + 4.
        Assert.Equal((1, 0, 1), (strongWeak.HomeWins, strongWeak.HomeDraws, strongWeak.HomeLosses));
        Assert.Equal(2.5, strongWeak.HomeYellowPerMatch);
        Assert.Equal(2.5, strongWeak.AwayYellowPerMatch);
        Assert.Equal((1, 1), (strongWeak.HomePenalties, strongWeak.AwayPenalties));
        Assert.Equal((2, 2, 1), (record.Categories[0].HomeWins, record.Categories[0].HomeDraws, record.Categories[0].HomeLosses));

        // Olayı olmayan türde kart / penaltı yok; aynı seviyede üst takım puan durumundan.
        var big = record.Categories.Single(c => c.Category == RefereeCategories.BigMatch);
        Assert.Null(big.YellowPerMatch);
        Assert.Null(big.StrongerPenalties);
        Assert.Equal(1, big.StrongerDraws);
    }

    [Fact]
    public void Build_WithoutStandings_UsesStrongListAndCountsOthersAsAverage()
    {
        var record = RefereeRecordBuilder.Build(Match, "Fatih Tokail", [Fixture(1, 1, 3, 1, 0)], [], null)!;

        Assert.Equal(RefereeCategories.StrongVsAverage, record.Categories[1].Category);
        Assert.Equal(1.0, record.Categories[0].GoalsPerMatch);
    }

    [Theory]
    [InlineData("Manchester City", TeamStrength.Tier.Strong)]
    [InlineData("Paris Saint Germain", TeamStrength.Tier.Strong)]
    [InlineData("Fenerbahçe", TeamStrength.Tier.Average)]
    [InlineData("Galatasaray", TeamStrength.Tier.Average)]
    [InlineData("Trabzonspor", TeamStrength.Tier.Weak)]
    [InlineData("Inter Turku", TeamStrength.Tier.Weak)]
    public void ClubTier_FollowsUefaRanking(string club, TeamStrength.Tier tier) =>
        Assert.Equal(tier, TeamStrength.ClubTier(club).Level);

    [Fact]
    public void Classifier_CountsChampionsLeagueZone_AndListedBigClubs_AsStrong()
    {
        // Samsunspor listede yok ama Şampiyonlar Ligi sırasında (3.): güçlü; Bayern München Almanya listesinde: puan durumu ne olursa olsun güçlü.
        var rows = Standings.Rows.Select(r => r.Rank == 3 ? r with { Description = "Champions League Qualification" } : r).ToList();
        var tierOf = TeamStrength.Classifier(Match, Standings with { Rows = rows });

        Assert.Equal(TeamStrength.Tier.Strong, tierOf(3, "Samsunspor")!.Level);
        Assert.Equal(TeamStrength.Tier.Average, tierOf(4, "T4")!.Level);

        var bundesliga = Match with { League = "Bundesliga", Country = "Germany" };
        Assert.Equal(TeamStrength.Tier.Strong, TeamStrength.Classifier(bundesliga, null)(157, "Bayern München")!.Level);
    }

    [Fact]
    public void Classifier_InEuropeanCup_UsesUefaRanking_AndNationsNeedFifaList()
    {
        var cup = Match with { Country = TeamStrength.International, League = "UEFA Champions League" };
        var tierOf = TeamStrength.Classifier(cup, null);

        Assert.Equal(TeamStrength.Tier.Strong, tierOf(null, "Inter")!.Level);
        Assert.Equal(RefereeCategories.StrongVsAverage, RefereeRecordBuilder.Category(tierOf(null, "Arsenal"), tierOf(null, "Galatasaray")));

        var nations = TeamStrength.Classifier(cup with { League = "UEFA Nations League" }, null);
        Assert.Null(nations(null, "Turkey"));
    }

    [Theory]
    [InlineData("Trabzonspor", "Inter Turku", RefereeCategories.StrongVsWeak)]   // Popüler (zayıf sıralı) – popüler olmayan zayıf
    [InlineData("Trabzonspor", "Samsunspor", RefereeCategories.BigMatch)]       // İki popüler kulüp de zayıf sıralı
    [InlineData("Galatasaray", "Inter Turku", RefereeCategories.StrongVsWeak)]  // Popüler (orta) – popüler olmayan zayıf
    [InlineData("Galatasaray", "Trabzonspor", RefereeCategories.AverageVsWeak)] // Biri orta: düzeltme yok
    [InlineData("Arsenal", "Galatasaray", RefereeCategories.StrongVsAverage)]
    public void Category_InEuropeanCup_LiftsPopularLeagueClubs(string home, string away, string category)
    {
        var tierOf = TeamStrength.Classifier(Match with { Country = TeamStrength.International, League = "UEFA Europa League" }, null);
        var (h, a) = TeamStrength.AdjustPair(tierOf(null, home), tierOf(null, away));

        Assert.Equal(category, RefereeRecordBuilder.Category(h, a));
    }

    [Theory]
    [InlineData("Inter", "Inter", true)]
    [InlineData("Inter", "Inter Turku", false)]
    [InlineData("AZ Alkmaar", "AZ Alkmaar 1967", true)]
    [InlineData("Fenerbahçe", "Fenerbahce", true)]
    [InlineData("AS Roma", "Roma", true)]
    public void SameTeam_SingleWordNeedsExactMatch(string listed, string name, bool same) =>
        Assert.Equal(same, TeamStrength.SameTeam(listed, name));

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
            new RefereeFixture(100, Kickoff, "F. Tokail", 1, "Galatasaray", 15, "T15", null, null),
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
    public async Task LoadAsync_AddsPreviousSeason_WhenThisSeasonHasFewMatches_AndSurvivesCardEventFailure()
    {
        // Bu sezon 1 maç (MinFixtures 5'ten az): önceki sezonun maçları eklenir. Kart olayları alınamasa da (dakikalık sınır) özet sonuçlarla döner.
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetSeasonFixturesAsync(203, 2026, It.IsAny<CancellationToken>())).ReturnsAsync([Fixture(1, 2, 3, 1, 1)]);
        odds.Setup(o => o.GetSeasonFixturesAsync(203, 2025, It.IsAny<CancellationToken>())).ReturnsAsync(
            [Fixture(200, 1, 2, 2, 0, "Fatih Tokail"), Fixture(201, 5, 6, 0, 0, "Arda Kardeşler")]);
        odds.Setup(o => o.GetFixtureDisciplineAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("rate limit"));

        var record = await RefereeRecordBuilder.LoadAsync(odds.Object, Match, Standings, CancellationToken.None);

        Assert.Equal(2, record!.Categories[0].Matches);
        Assert.Null(record.Categories[0].YellowPerMatch);
    }

    [Fact]
    public async Task LoadAsync_UsesTopLeagueMatches_ForACupMatch()
    {
        // Türkiye Kupası maçı: hakemin kupada maçı yok; Süper Lig'de bu sezon yönettiği maçlar kullanılır, başlıkta iki turnuva yazılır.
        var cup = Match with { League = "Ziraat Türkiye Kupası", LeagueId = 206 };
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetSeasonFixturesAsync(206, 2026, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        odds.Setup(o => o.GetSeasonFixturesAsync(203, 2026, It.IsAny<CancellationToken>())).ReturnsAsync(
            [Fixture(1, 2, 3, 1, 1), Fixture(2, 1, 4, 2, 0), Fixture(3, 5, 6, 0, 1), Fixture(4, 7, 8, 1, 1), Fixture(5, 9, 10, 3, 0)]);
        odds.Setup(o => o.GetFixtureDisciplineAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var record = await RefereeRecordBuilder.LoadAsync(odds.Object, cup, Standings, CancellationToken.None);

        Assert.Equal(5, record!.Categories[0].Matches);
        Assert.Equal("Ziraat Türkiye Kupası · Süper Lig", record.League);
        odds.Verify(o => o.GetSeasonFixturesAsync(206, 2025, It.IsAny<CancellationToken>()), Times.Never);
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