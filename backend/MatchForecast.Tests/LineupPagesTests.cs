using System.Net;
using System.Text;
using MatchForecast.Api.Services.Referees;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace MatchForecast.Tests;

// API-Football iki takımın resmi 11'ini vermediyse TFF'nin maç sayfasından okunur (LineupPages).
public class LineupPagesTests
{
    private static readonly MatchSummary Cup = new(1, new DateTimeOffset(2026, 12, 24, 13, 0, 0, TimeSpan.FromHours(3)), "Türkiye Kupası", "Turkey",
        "Gaziantep FK", "Balıkesirspor", "1H", HomeTeamId: 3573, AwayTeamId: 3568, LeagueId: 206);

    private static readonly SquadPlayer[] Squad =
    [
        new(10, "J. Bacuna", SquadPlayer.Midfielder, 7, "bacuna.png"), new(11, "C. Aslan", SquadPlayer.Goalkeeper, 81, null),
        new(12, "H. Dervişoğlu", SquadPlayer.Attacker, 9, null), new(13, "M. Kızıldağ", SquadPlayer.Defender, 3, null)
    ];

    private static string Player(int team, string list, int row, int number, string name) =>
        $"""<span id="x_grdTakim{team}_rpt{list}_ctl{row:00}_formaNo">{number}.</span><a id="x_grdTakim{team}_rpt{list}_ctl{row:00}_lnkOyuncu" href="#">{name}</a>""";

    private static string Team(int team, params (int Number, string Name)[] first) =>
        $"""<span id="x_grdTakim{team}_rptKadrolar_ctl00_Label1">İlk 11</span>"""
        + string.Concat(first.Concat(Enumerable.Range(1, 11 - first.Length).Select(i => (Number: 40 + i, Name: $"OYUNCU {(char)('A' + i)}DI")))
            .Select((p, i) => Player(team, "Kadrolar", i + 1, p.Number, p.Name)))
        + Player(team, "Yedekler", 1, 19, "SERDAR DURSUN")
        + $"""<a id="x_grdTakim{team}_rptTeknikKadro_ctl01_lnkTeknikSorumlu" href="#">VOLKAN  DEM&#304;REL</a>""";

    private static string Page => Team(1, (81, "CEMİLHAN ASLAN"), (7, "JUNINHO GRACIELO BACUNA"), (28, "HALİL İBRAHİM DERVİŞOĞLU"), (4, "ARDA KIZILDAĞ")) + Team(2);

    [Fact]
    public void Parse_ReadsElevenBenchAndCoach_AndRejectsAnIncompleteEleven()
    {
        var sheet = LineupPages.Parse(Page, 1)!;

        Assert.Equal(11, sheet.Players.Count);
        Assert.Equal(new LineupPages.Listed(81, "CEMİLHAN ASLAN"), sheet.Players[0]);
        Assert.Equal([new LineupPages.Listed(19, "SERDAR DURSUN")], sheet.Substitutes);
        Assert.Equal("Volkan Demirel", sheet.Coach);
        Assert.Null(LineupPages.Parse(Player(1, "Kadrolar", 1, 81, "CEMİLHAN ASLAN"), 1));
        Assert.Null(LineupPages.Parse("<html>bakım</html>", 1));
    }

    // Soyadıyla birlikte numara ya da baş harf tutmalı: "ARDA KIZILDAĞ" kadrodaki "M. Kızıldağ" değildir.
    [Fact]
    public void ToLineup_MatchesTheSquad_AndKeepsUnknownPlayersByName()
    {
        var lineup = LineupPages.ToLineup("Gaziantep FK", LineupPages.Parse(Page, 1)!, Squad);

        Assert.Equal(TeamLineup.Official, lineup.Kind);
        Assert.Null(lineup.Formation);
        Assert.Equal(["C. Aslan", "J. Bacuna", "H. Dervişoğlu"], lineup.Players.Take(3).Select(p => p.Name));
        Assert.Equal((10, 7, "bacuna.png"), (lineup.Players[1].PlayerId, lineup.Players[1].Number, lineup.Players[1].Photo));
        Assert.Equal(28, lineup.Players[2].Number);
        Assert.Contains(lineup.Players, p => p is { Name: "A. Kızıldağ", Number: 4, PlayerId: null });
    }

    [Fact]
    public async Task CompleteAsync_FillsTheMissingTeam_AndSharesItThroughTheLineupCache()
    {
        var cache = new InMemoryRedisCacheService();
        await cache.SetAsync(CacheKeys.RefereePages, new Dictionary<int, RefereePages.Officials> { [1] = new("Yusuf Ziya Gündüz", null, null, 376886) });
        await cache.SetAsync(CacheKeys.RefereePagesChecked, true);
        var handler = new PageHandler();
        var (pages, odds) = Create(cache, handler);
        var away = new TeamLineup("Balıkesirspor", "4-4-2", [], TeamLineup.Official);

        var result = await pages.CompleteAsync(Cup, [away], odds, CancellationToken.None);

        Assert.Equal(["Gaziantep FK", "Balıkesirspor"], result.Select(l => l.Team));
        Assert.Same(away, result[1]);
        Assert.EndsWith("macID=376886", handler.Url);
        Assert.Equal(2, (await cache.GetAsync<List<TeamLineup>>(CacheKeys.Lineups(1)))!.Count);

        // Aynı maçın sayfası 5 dakika içinde yeniden okunmaz; iki 11 de varsa hiç okunmaz.
        await pages.CompleteAsync(Cup, [], odds, CancellationToken.None);
        await pages.CompleteAsync(Cup with { Id = 2 }, [away, away], odds, CancellationToken.None);
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task CompleteAsync_WithoutAMatchPage_ReturnsTheKnownLineups()
    {
        var cache = new InMemoryRedisCacheService();
        await cache.SetAsync(CacheKeys.RefereePagesChecked, true);
        var handler = new PageHandler();
        var (pages, odds) = Create(cache, handler);

        Assert.Empty(await pages.CompleteAsync(Cup, [], odds, CancellationToken.None));
        Assert.Equal(0, handler.Requests);
    }

    private static (LineupPages Pages, IOddsProvider Odds) Create(IRedisCacheService cache, PageHandler handler)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetSquadAsync(3573, It.IsAny<CancellationToken>())).ReturnsAsync(Squad);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        var configuration = new ConfigurationBuilder().Build();
        var referees = new RefereePages(http.Object, new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), cache, configuration,
            Options.Create(new OddsProviderOptions { ApiKey = "test" }), NullLogger<RefereePages>.Instance, TimeProvider.System);

        return (new LineupPages(http.Object, referees, cache, configuration, NullLogger<LineupPages>.Instance), odds.Object);
    }

    private sealed class PageHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public string? Url { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Url = request.RequestUri!.ToString();

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetBytes(Page))
            });
        }
    }
}
