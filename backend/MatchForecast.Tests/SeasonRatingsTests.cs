using System.Net;
using System.Text;
using System.Text.Json;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace MatchForecast.Tests;

// Maç maç sezon verisinden beklenti (SeasonRatings), eksik oyuncu payı, ek bilgiler ve maç sonu piyasa ağırlığı.
public class SeasonRatingsTests
{
    private static readonly DateTimeOffset Kickoff = new(2026, 12, 20, 19, 0, 0, TimeSpan.Zero);
    private static readonly ForecastOptions Options = new() { GoalBaselineMinLeagueMatches = 4 };
    private static readonly Dictionary<int, FixtureStats> NoStats = [];

    private static MatchSummary Match(int home = 1, int away = 2, string country = "Turkey", string? round = "Regular Season - 16", int league = 203) =>
        new(999, Kickoff, "Süper Lig", country, "Ev", "Dep", "NS", HomeTeamId: home, AwayTeamId: away, LeagueId: league, Season: 2026, Round: round);

    private static RefereeFixture Game(int id, int daysAgo, int home, int away, int homeGoals, int awayGoals) =>
        new(id, Kickoff.AddDays(-daysAgo), null, home, $"T{home}", away, $"T{away}", homeGoals, awayGoals, homeGoals > 0 ? 1 : 0, 0);

    // Dört takımlı lig, herkes 1-1 berabere: güçler eşit.
    private static List<RefereeFixture> Level() =>
        Enumerable.Range(0, 24).Select(i => Game(i + 1, 200 - i * 7, i % 4 + 1, (i + 1 + i / 4 % 3) % 4 + 1, 1, 1)).ToList();

    [Fact]
    public void ForLeague_RecentMatchesWeighMore()
    {
        // Takım 1 aynı iki sonucu alır (4-0 ve 0-0); yalnızca hangisinin yeni olduğu değişir.
        var level = Level();
        var hot = SeasonRatings.ForLeague(Match(), [.. level, Game(101, 190, 1, 3, 0, 0), Game(102, 5, 1, 3, 4, 0)], [], NoStats, Options)!;
        var cold = SeasonRatings.ForLeague(Match(), [.. level, Game(101, 190, 1, 3, 4, 0), Game(102, 5, 1, 3, 0, 0)], [], NoStats, Options)!;

        Assert.True(hot.Home > cold.Home);
        Assert.Equal(GoalBaselineSource.Season, hot.Source);
    }

    [Fact]
    public void ForLeague_UsesXg_AndIgnoresMatchesAfterKickoff()
    {
        var games = Level();
        var stats = games.ToDictionary(g => g.FixtureId, g => new FixtureStats(g.FixtureId, g.HomeTeamId == 1 ? 3.0 : 1.0, g.AwayTeamId == 1 ? 3.0 : 1.0, 10, 4));
        var plain = SeasonRatings.ForLeague(Match(), games, [], NoStats, Options)!;
        var withXg = SeasonRatings.ForLeague(Match(), games, [], stats, Options)!;
        var withFuture = SeasonRatings.ForLeague(Match(), [.. games, Game(500, -3, 1, 2, 9, 0)], [], NoStats, Options)!;

        Assert.True(withXg.Home > plain.Home);
        Assert.True(withXg.UsesXg);
        Assert.False(plain.UsesXg);
        Assert.Equal((10.0, 4.0), (withXg.Corners, withXg.YellowCards));
        Assert.Null(plain.Corners);
        Assert.Equal(plain, withFuture);
    }

    [Fact]
    public void ForLeague_YellowCards_FollowTheReferee()
    {
        // Hakem A'nın maçlarında 6, diğerlerinde 3 sarı kart; takımlar her iki grupta da oynar.
        var games = Level().Select(g => g with { Referee = g.FixtureId % 2 == 0 ? "Halil Umut Meler" : "B. Other" }).ToList();
        var stats = games.ToDictionary(g => g.FixtureId, g => new FixtureStats(g.FixtureId, null, null, 10, g.FixtureId % 2 == 0 ? 6 : 3));
        GoalBaseline With(string? referee) => SeasonRatings.ForLeague(Match() with { Referee = referee }, games, [], stats, Options)!;
        var (strict, lenient, unknown) = (With("H. Meler"), With("B. Other"), With(null));

        Assert.True(strict.YellowCards > unknown.YellowCards && unknown.YellowCards > lenient.YellowCards);
        Assert.Equal([GoalBaseline.RefereeIncluded], strict.Adjustments);
        Assert.Empty(unknown.Adjustments);
        Assert.Empty(With("New Referee").Adjustments);
        Assert.Equal(unknown.YellowCards, With("New Referee").YellowCards);
        Assert.Equal((unknown.Home, unknown.Away, unknown.Corners), (strict.Home, strict.Away, strict.Corners));
    }

    [Fact]
    public void ForLeague_NeedsBothTeams_AndEnoughMatches()
    {
        Assert.Null(SeasonRatings.ForLeague(Match(away: 77), Level(), [], NoStats, Options));
        Assert.Null(SeasonRatings.ForLeague(Match(), Level(), [], NoStats, new ForecastOptions { GoalBaselineMinLeagueMatches = 100 }));
    }

    [Fact]
    public void Elo_RewardsBeatingStrongerOpponent_AndPullsBackBetweenSeasons()
    {
        var before = SeasonRatings.Elo(Level(), [], Kickoff);
        var after = SeasonRatings.Elo([.. Level(), Game(101, 5, 1, 2, 2, 0)], [], Kickoff);
        Assert.True(after[1] > before[1]);
        Assert.True(after[2] < before[2]);

        // Önceki sezonun farkı azalarak taşınır; yeni takım ortalamanın altında başlar.
        List<RefereeFixture> lastSeason = [Game(201, 400, 1, 2, 5, 0), Game(202, 390, 1, 2, 5, 0)];
        var old = SeasonRatings.Elo([], lastSeason, Kickoff.AddDays(-380));
        var next = SeasonRatings.Elo([Game(203, 10, 9, 8, 0, 0)], lastSeason, Kickoff);
        Assert.InRange(next[1], 1500, old[1]);
        Assert.True(next[9] < 1500);
    }

    [Fact]
    public async Task Loader_CupMatch_ComparesTeamsFromDifferentLeagues()
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetSeasonFixturesAsync(203, 2026, It.IsAny<CancellationToken>())).ReturnsAsync([Game(1, 30, 1, 3, 1, 1)]);
        odds.Setup(o => o.GetSeasonFixturesAsync(204, 2026, It.IsAny<CancellationToken>())).ReturnsAsync([Game(2, 30, 2, 4, 1, 1)]);
        odds.Setup(o => o.GetSeasonFixturesAsync(It.IsAny<int>(), 2025, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        TeamRecentMatch League(int id) => new(Kickoff.AddDays(-30), "Lig", "D", IsLeague: true, LeagueId: id, Season: 2026);

        var cup = Match(round: "Round of 32", league: 206);
        var baseline = await SeasonRatingsLoader.LoadAsync(odds.Object, cup, [League(203)], [League(204)], Options, CancellationToken.None);

        // Üst lig takımı alt lig takımına karşı belirgin favori.
        Assert.Equal(GoalBaselineSource.Cup, baseline!.Source);
        Assert.True(baseline.Home > 2 && baseline.Away < 1);
        // Ligi listede olmayan takım: hesap yok.
        Assert.Null(await SeasonRatingsLoader.LoadAsync(odds.Object, cup, [League(203)], [League(9999)], Options, CancellationToken.None));
    }

    [Theory]
    [InlineData(203, true, 2026, GoalBaselineSource.Season)]
    [InlineData(203, false, 2026, GoalBaselineSource.Cup)]
    [InlineData(204, true, 2026, GoalBaselineSource.Cup)]
    [InlineData(203, true, 2025, GoalBaselineSource.Cup)]
    public async Task Loader_CupMatch_UsesLeagueData_OnlyForTeamsOfTheSameTopLeagueWithXg(int league, bool hasXg, int awaySeason, string expected)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetSeasonFixturesAsync(league, 2026, It.IsAny<CancellationToken>())).ReturnsAsync(Level());
        odds.Setup(o => o.GetSeasonFixturesAsync(league, 2025, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        odds.Setup(o => o.GetSeasonFixturesAsync(league, 2024, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        odds.Setup(o => o.GetSeasonStatsAsync(league, 2026, It.IsAny<IReadOnlyList<RefereeFixture>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Level().Select(g => new FixtureStats(g.FixtureId, hasXg ? 1.2 : null, hasXg ? 1.0 : null, 10, 4)).ToList());
        TeamRecentMatch Last(int season) => new(Kickoff.AddDays(-7), "Lig", "D", IsLeague: true, LeagueId: league, Season: season);
        if (awaySeason == 2025)
            odds.Setup(o => o.GetSeasonFixturesAsync(league, 2025, It.IsAny<CancellationToken>())).ReturnsAsync(Level());

        var baseline = await SeasonRatingsLoader.LoadAsync(odds.Object, Match(round: "Group Stage - 3", league: 206), [Last(2026)], [Last(awaySeason)], Options,
            CancellationToken.None);

        Assert.Equal(expected, baseline!.Source);
        Assert.Null(baseline.Corners);
        Assert.Null(baseline.YellowCards);
        Assert.Null(baseline.FirstHalf);
        // Alt ligde ya da sezonu tutmayan takımda istatistik istenmez.
        odds.Verify(o => o.GetSeasonStatsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<IReadOnlyList<RefereeFixture>>(), It.IsAny<CancellationToken>()),
            league == 203 && awaySeason == 2026 ? Times.AtLeastOnce() : Times.Never());
    }

    [Fact]
    public void Prompt_CupMatch_NamesEachTeamsOwnLeague()
    {
        TeamForm Form(string team, int league, string name, int season = 2026) => new(team, null, null, null, null, null,
            Recent: [new TeamRecentMatch(Kickoff.AddDays(-3), "Türkiye Kupası", "W", IsLeague: false, LeagueId: 206, Season: 2026),
                new TeamRecentMatch(Kickoff.AddDays(-7), name, "D", IsLeague: true, LeagueId: league, Season: season)]);
        string Prompt(MatchSummary match, TeamForm away) =>
            ForecastPrompt.BuildUser(match, new AbsenceReport(AbsenceReport.Ready, [], [], Kickoff, Form: [Form("Ev", 203, "Süper Lig"), away]));
        var cup = Match(round: "Group Stage - 3", league: 206);

        Assert.Contains("Takımların kendi ligi (bu sezon): Ev Süper Lig; Dep Süper Lig. Aynı ligdeler.", Prompt(cup, Form("Dep", 203, "Süper Lig")));
        Assert.Contains("Takımların kendi ligi (bu sezon): Ev Süper Lig; Dep 1. Lig.", Prompt(cup, Form("Dep", 204, "1. Lig")));
        Assert.DoesNotContain("Aynı ligdeler", Prompt(cup, Form("Dep", 204, "1. Lig")));
        // Geçen sezonun ligi yazılmaz (takım yükselmiş ya da düşmüş olabilir); lig maçında satır yoktur.
        Assert.Contains("(bu sezon): Ev Süper Lig.", Prompt(cup, Form("Dep", 204, "1. Lig", 2025)));
        Assert.DoesNotContain("Takımların kendi ligi", Prompt(Match(), Form("Dep", 203, "Süper Lig")));
    }

    [Fact]
    public void Anchor_LimitsCornersCardsAndFirstHalf_ButDoesNotInventThem()
    {
        var baseline = new GoalBaseline(1.5, 1.0, 1.5, 1.1, 100) { Corners = 10, YellowCards = 4, FirstHalf = 1.1 };
        var ai = new AiStatsResponse("", "", new AiMetric(1.5, "a"), new AiMetric(1.0, "b"), new AiMetric(2.4, "c"), new AiMetric(15, "d"), new AiMetric(2, "e"), null);

        var anchored = baseline.Anchor(ai, 0.2, 0.25);

        Assert.Equal((12.5, 3.0), (anchored.Corners!.Expected, anchored.YellowCards!.Expected));
        Assert.Equal(1.38, anchored.FirstHalfGoals!.Expected!.Value, 2);
        Assert.Null(baseline.Anchor(ai with { Corners = null }, 0.2, 0.25).Corners);
    }

    [Fact]
    public void AbsenceImpact_WritesShares_AndLowersOnlyCertainAbsences()
    {
        IReadOnlyList<PlayerSeasonStats> stats = [new(7, "Golcü", 15, 15, 1300, 9, 3, 7.5), new(8, "Bek", 15, 15, 1350, 0, 3, 7.0), new(9, "Kanat", 15, 10, 900, 3, 2, 7.1)];
        IReadOnlyList<TeamAbsence> absences =
        [
            new("Ev", "Başka yazım", TeamAbsence.Injured, LocalizedText.Of("Diz", "Knee"), PlayerId: 7),
            new("Ev", "Kanat", TeamAbsence.Doubtful, LocalizedText.Of("Kas", "Muscle")),
            new("Dep", "Golcü", TeamAbsence.Injured, LocalizedText.Of("Diz", "Knee"))
        ];

        var shared = AbsenceImpact.WithShares(absences, "Ev", stats);

        Assert.Equal((0.6, 0.96), (shared[0].ContributionShare, shared[0].MinutesShare));
        Assert.Null(shared[2].ContributionShare);
        // Şüpheli oyuncu sayılmaz: 1 - 0,2 × 0,6
        Assert.Equal(0.88, AbsenceImpact.GoalFactor(shared, "Ev", 0.2), 6);
        Assert.Equal(1, AbsenceImpact.GoalFactor(shared, "Dep", 0.2));

        var baseline = new GoalBaseline(2, 1, 1.5, 1.1, 100).WithAbsences(0.88, 1);
        Assert.Equal((1.76, 1.0, true), (baseline.Home, baseline.Away, baseline.AbsencesApplied));
        var prompt = ForecastPrompt.BuildUser(Match(), new AbsenceReport(AbsenceReport.Ready, shared, [], Kickoff), goalBaseline: baseline);
        Assert.Contains("gol ve asist payı %60, süre payı %96", prompt);
        Assert.Contains("(eksiklerin ve ilk 11'in payı dahil)", prompt);
    }

    [Fact]
    public void MatchNotes_WritesOnlyKnownEffects()
    {
        var busy = Enumerable.Range(1, 4).Select(i => new TeamRecentMatch(Kickoff.AddDays(-3 * i), "Lig", "W")).ToList();
        IReadOnlyList<PlayerSeasonStats> players = [new(7, "Penaltıcı", 15, 15, 1300, 9, 3, 7.5, PenaltiesScored: 4)];
        var home = new MatchNotes.Side("Ev", busy, players, new TeamCoachRecord("Yeni Hoca", new DateOnly(2026, 12, 8), []));
        var away = new MatchNotes.Side("Dep", [], [], new TeamCoachRecord("Eski Hoca", new DateOnly(2024, 7, 1), []));

        var notes = MatchNotes.Build(Match(), home, away, [new TeamAbsence("Ev", "x", TeamAbsence.Suspended, LocalizedText.Empty, PlayerId: 7)], 1234);

        Assert.Equal(
        [
            "Yeni teknik direktör: Ev Yeni Hoca (12 gündür görevde).", "Maç yoğunluğu (son 14 gün): Ev 4 maç oynadı.",
            "Seyahat: Dep yaklaşık 1250 km yol geliyor.", "Penaltıcı: Ev Penaltıcı (4 penaltı golü, bu maçta eksik)."
        ], notes);
        Assert.Empty(MatchNotes.Build(Match(), away, away, [], 120));

        // Kaynakta penaltı yoksa aramadaki penaltıcı; eksik listesiyle adından eşlenir.
        var researched = away with { Name = "Ev", Penalties = new TeamPenalties("Ev", 5, 1, "Mauro Icardi", 4) };
        Assert.Equal(["Penaltıcı: Ev Mauro Icardi (4 penaltı golü, bu maçta eksik)."],
            MatchNotes.Build(Match(), researched, away, [new TeamAbsence("Ev", "M. Icardi", TeamAbsence.Injured, LocalizedText.Empty)], null));
        Assert.Contains("- Seyahat: Dep", ForecastPrompt.BuildUser(Match(), notes: notes));
    }

    [Fact]
    public void BlendGoals_MovesTowardsMarket_AndRecoversMarketGoals()
    {
        var scores = new ScoreMatrix(2.1, 0.8, -0.1);
        var (h, d, a) = scores.Outcome();
        var odds = new MarketOdds(5, new MarketPrice(h, 0), new MarketPrice(d, 0), new MarketPrice(a, 0), new MarketPrice(scores.Total().Over(2.5m), 0), null);

        var market = MarketBlender.MarketGoals(odds, -0.1)!.Value;
        Assert.Equal(2.1, market.Home, 1);
        Assert.Equal(0.8, market.Away, 1);

        var ai = new AiStatsResponse("", "", new AiMetric(1.2, "a"), new AiMetric(1.2, "b"), new AiMetric(1.0, "c"), null, null, null);
        var blended = MarketBlender.BlendGoals(ai, odds, 0.2, -0.1);
        Assert.InRange(blended.HomeGoals!.Expected!.Value, 1.3, 1.4);
        Assert.InRange(blended.AwayGoals!.Expected!.Value, 1.08, 1.15);
        Assert.Equal("a", blended.HomeGoals.Reasoning);
        Assert.Same(ai, MarketBlender.BlendGoals(ai, odds, 0, -0.1));
        Assert.Same(ai, MarketBlender.BlendGoals(ai, MarketOdds.Empty, 0.2, -0.1));
    }

    private const string StatsBody = """
        { "errors": [], "response": [
          { "fixture": { "id": 1 }, "statistics": [
            { "statistics": [ { "type": "Corner Kicks", "value": 6 }, { "type": "Yellow Cards", "value": null }, { "type": "expected_goals", "value": "1.40" } ] },
            { "statistics": [ { "type": "Corner Kicks", "value": 3 }, { "type": "Yellow Cards", "value": 2 }, { "type": "expected_goals", "value": "0.60" } ] } ] },
          { "fixture": { "id": 2 }, "statistics": [] } ] }
        """;

    [Fact]
    public void ParseFixtureStats_SumsBothTeams_AndSkipsMatchWithoutStatistics()
    {
        using var doc = JsonDocument.Parse(StatsBody);

        Assert.Equal(new FixtureStats(1, 1.4, 0.6, 9, 2), Assert.Single(ApiFootballOddsProvider.ParseFixtureStats(doc.RootElement)));
    }

    [Fact]
    public async Task GetSeasonStats_RequestsEachMatchOnce_ButRetriesFreshMatch()
    {
        var requests = new List<string>();
        var http = new HttpClient(new StubHandler(requests)) { BaseAddress = new Uri("https://api.test/") };
        var provider = new ApiFootballOddsProvider(http, new InMemoryRedisCacheService(), Microsoft.Extensions.Options.Options.Create(new OddsProviderOptions()),
            NullLogger<ApiFootballOddsProvider>.Instance);
        RefereeFixture Played(int id, int daysAgo) => new(id, DateTimeOffset.UtcNow.AddDays(-daysAgo), null, 1, "A", 2, "B", 1, 0);
        // 1: istatistiği var; 2: eski ve istatistiği yok (bir daha istenmez); 3: yeni bitmiş, istatistiği henüz yok.
        IReadOnlyList<RefereeFixture> fixtures = [Played(1, 40), Played(2, 40), Played(3, 1)];

        await provider.GetSeasonStatsAsync(203, 2026, fixtures, CancellationToken.None);
        var stats = await provider.GetSeasonStatsAsync(203, 2026, fixtures, CancellationToken.None);

        Assert.Equal([1, 2], stats.Select(s => s.FixtureId).Order());
        Assert.Equal(2, requests.Count);
        Assert.Contains("ids=1-2-3", requests[0]);
        Assert.EndsWith("ids=3", requests[1]);
    }

    private sealed class StubHandler(List<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            requests.Add(request.RequestUri!.ToString());

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(StatsBody, Encoding.UTF8, "application/json") });
        }
    }
}
