using System.Net;
using MatchForecast.Api.Services.Matches;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace MatchForecast.Tests;

// Kanallar yayıncıların kendi sayfalarından: Türkiye Kupası (A Spor) ve beIN SPORTS ligleri (BroadcastPages).
public class BroadcastPagesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.FromHours(3));

    private static string Frame(string date, string home, string away, string? channel) => $"""
        <div class="fixFrame view-10" match-id="1"><div class="info">{date}<br>&#199;arşamba</div><div class="hour">20:30</div>
        <div class="channel">{(channel is null ? "" : $"<img class=\"lazyload\" src=\"i.gif\" data-src=\"x.png\" alt=\"{channel}\" title=\"{channel}\">")}</div>
        <a><img alt="{home}"> <span class="team">{home}</span> </a><a><img alt="{away}"> <span class="team">{away}</span> </a></div>
        """;

    private static readonly string Page = Frame("23 Aralık 2026", "GALATASARAY", "MUS 1984 MUSSPOR", "ATV")
        + Frame("23 Aralık 2026", "MİSİRLİ.COM.TR KARAG&#220;MR&#220;K", "&#199;AYKUR RİZESPOR", "A Spor")
        + Frame("24 Aralık 2026", "BEŞİKTAŞ", "ESKİŞEHİRSPOR", "A Haber")
        + Frame("24 Aralık 2026", "G&#214;ZTEPE", "ARCA &#199;ORUM FK", null);

    private static MatchSummary Cup(int id, string home, string away, int day = 23, string league = "Cup") =>
        new(id, new DateTimeOffset(2026, 12, day, 20, 30, 0, TimeSpan.FromHours(3)), league, "Turkey", home, away, "NS");

    [Fact]
    public void ParseCup_ReadsKickoffTeamsAndChannel_AndSkipsRowsWithoutChannel()
    {
        var fixtures = BroadcastPages.ParseCup(Page);

        Assert.Equal(3, fixtures.Count);
        Assert.Equal(new BroadcastPages.Listing(BroadcastPages.TurkishCup, new DateTime(2026, 12, 23, 20, 30, 0), "MİSİRLİ.COM.TR KARAGÜMRÜK", "ÇAYKUR RİZESPOR", "A Spor"), fixtures[1]);
        Assert.Empty(BroadcastPages.ParseCup("<html>bakım</html>"));
        Assert.Empty(BroadcastPages.ParseLeagues("<html>bakım</html>"));
    }

    [Theory]
    [InlineData("England", "Championship", null, "S Sport Plus, Sky Sports")]
    [InlineData("England", "Championship", "sky sports", "S Sport Plus, Sky Sports")]
    [InlineData("England", "Championship", "beIN SPORTS 3", "beIN SPORTS 3")]
    [InlineData("England", "Premier League", null, null)]
    [InlineData("Scotland", "Championship", "Sky Sports", "Sky Sports")]
    public void WithDefault_OnlyForTheEnglishChampionship(string country, string league, string? channel, string? expected) =>
        Assert.Equal(expected, BroadcastPages.WithDefault(new MatchSummary(1, DateTimeOffset.Now, league, country, "Ev", "Dep", "NS"), channel));

    [Fact]
    public void Match_UsesDayAndTeamNames_AndOnlyTheCup()
    {
        var channels = BroadcastPages.Match(BroadcastPages.ParseCup(Page),
        [
            Cup(1, "Galatasaray", "Muş Spor Kulübü"),
            Cup(2, "Fatih Karagümrük", "Rizespor"),
            Cup(3, "Beşiktaş", "Eskişehirspor", day: 24),
            Cup(4, "Beşiktaş", "Sivasspor"),                            // Beşiktaş'ın sayfadaki maçı başka gün
            Cup(5, "Galatasaray", "Rizespor", league: "Süper Lig")     // Kupa değil
        ]);

        Assert.Equal(new Dictionary<int, string> { [1] = "ATV", [2] = "A Spor", [3] = "A Haber" }, channels);
    }

    // beIN SPORTS'un haftalık listesi: aynı kulübün basketbol maçı ve "EXTRA" bölümü karışmaz.
    [Fact]
    public void Leagues_AreMatchedByCompetitionDayAndTeams()
    {
        var listings = BroadcastPages.ParseLeagues(LeaguePage);
        Assert.Equal(7, listings.Count);

        var channels = BroadcastPages.Match(listings,
        [
            League(1, "England", "Premier League", "Manchester United", "Nottingham Forest", 27, 19, 30),
            League(2, "England", "Premier League", "Fulham", "Brighton", 26, 18, 0),
            League(3, "Turkey", "Süper Lig", "Beşiktaş", "Kocaelispor", 26, 20, 0),
            League(4, "Turkey", "1. Lig", "Bodrum FK", "Sarıyer", 26, 13, 30),
            League(5, "Portugal", "Primeira Liga", "Guimaraes", "Braga", 28, 21, 0),          // Yalnızca Braga tanınır, saat aynı
            League(6, "France", "Ligue 1", "Paris Saint Germain", "Nice", 26, 23, 0),
            League(7, "England", "Premier League", "Everton", "Brighton", 26, 21, 0),         // Tek takım, saat farklı
            League(8, "Russia", "Premier League", "Fulham", "Brighton", 26, 18, 0),           // Başka ülke
            League(9, "Turkey", "Süper Lig", "Trabzonspor", "Göztepe", 26, 17, 0)             // Yalnızca basketbolda var
        ]);

        Assert.Equal(new Dictionary<int, string>
        {
            [1] = "beIN SPORTS 3",
            [2] = "beIN SPORTS 4",
            [3] = "beIN SPORTS 1, beIN SPORTS HABER",
            [4] = "beIN SPORTS 2",
            [5] = "beIN SPORTS 3",
            [6] = "beIN SPORTS MAX 1"
        }, channels);
    }

    private const string LeaguePage = """
        <script>var x = "18:00 | A - B | C";</script><div><p>Futbol, basketbol ...<br />
        &nbsp;<br />
        <strong><span style="color: #ff0000;">PREMIER LEAGUE - (17. HAFTA)</span></strong></p>
        <p><strong>26 Aralık 2026 Cumartesi</strong></p>
        <p>18:00 | FULHAM - BRIGHTON &amp; HOVE ALBION | beIN SPORTS 4</p>
        <p><strong>27 Aralık 2026 Pazar</strong></p>
        <p>19:30 | MANCHESTER UNITED - NOTTINGHAM FOREST | beIN SPORTS 3 - 4K</p>
        <p>PREMIER LEAGUE EXTRA - (17. HAFTA)</p><p>27 Aralık 2026 Pazar</p>
        <p>19:30 | MANCHESTER UNITED - NOTTINGHAM FOREST | beIN CONNECT</p>
        <p>TRENDYOL S&Uuml;PER LİG - (17. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>20:00 | BEŞİKTAŞ - KOCAELİSPOR | beIN SPORTS 1 &amp; beIN SPORTS HABER</p>
        <p>TRENDYOL 1. LİG - (19. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>13:30 | BODRUM FK - SARIYER (beIN SPORTS 2 - 4K)</p>
        <p>LIGA PORTUGAL - (16. HAFTA)</p><p>28 Aralık 2026 Pazartesi</p>
        <p>21:00 | VITORIA SC - SC BRAGA | beIN SPORTS 3</p>
        <p>LIGUE 1 - (17. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>23:00 | PARIS SAINT-GERMAIN - OGC NICE | beIN SPORTS MAX 1</p>
        <p>EFL CHAMPIONSHIP - (23. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>15:30 | WREXHAM - LEICESTER CITY | beIN SPORTS 5</p>
        <p>TÜRKİYE SİGORTA BASKETBOL SÜPER LİGİ - (13. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>17:00 | TRABZONSPOR - GÖZTEPE | beIN SPORTS 5</p>
        <p>STARLIGUE - (15. HAFTA)</p><p>26 Aralık 2026 Cumartesi</p>
        <p>22:00 | PARIS SAINT-GERMAIN HANDBALL - NIMES | beIN SPORTS 5</p></div>
        """;

    private static MatchSummary League(int id, string country, string league, string home, string away, int day, int hour, int minute) =>
        new(id, new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(3)), league, country, home, away, "NS");

    // Her sayfa bir kez okunur; biten maçın eski kaydı korunur.
    [Fact]
    public async Task GetAsync_ReadsEachPageOnce_AndKeepsKnownChannels()
    {
        var cache = new InMemoryRedisCacheService();
        await cache.SetAsync(CacheKeys.BroadcastPages, new Dictionary<int, string> { [9] = "A Spor" });
        var handler = new PageHandler(HttpStatusCode.OK);
        var store = Create(cache, handler);

        var first = await store.GetAsync();
        var second = await store.GetAsync();

        Assert.Equal(("A Spor", "ATV"), (first[9], first[1]));
        Assert.Equal("ATV", second[1]);
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task GetAsync_WhenThePagesFail_ReturnsKnownChannels()
    {
        var cache = new InMemoryRedisCacheService();
        await cache.SetAsync(CacheKeys.BroadcastPages, new Dictionary<int, string> { [9] = "A Spor" });

        Assert.Equal("A Spor", Assert.Single(await Create(cache, new PageHandler(HttpStatusCode.ServiceUnavailable)).GetAsync()).Value);
    }

    private static BroadcastPages Create(IRedisCacheService cache, PageHandler handler)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        odds.Setup(o => o.GetMatchesAsync(new DateOnly(2026, 12, 23), It.IsAny<CancellationToken>())).ReturnsAsync([Cup(1, "Galatasaray", "Muş Spor Kulübü")]);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Returns(Now);

        return new BroadcastPages(http.Object, new ServiceCollection().AddSingleton(odds.Object).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            cache, new ConfigurationBuilder().Build(), Options.Create(new OddsProviderOptions { ApiKey = "test" }), NullLogger<BroadcastPages>.Instance, clock.Object);
    }

    private sealed class PageHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;

            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(Page) });
        }
    }
}
