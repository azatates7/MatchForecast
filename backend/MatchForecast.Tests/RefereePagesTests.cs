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
using Xunit;

namespace MatchForecast.Tests;

// Türkiye lig ve kupa maçlarının hakemleri TFF'nin sayfasından (RefereePages).
public class RefereePagesTests
{
    private const string Page = """
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt">20:00</span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">FENERBAH&#199;E A.Ş.</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">SAMSUNSPOR A.Ş.</a>
        <a id="x_hakem" href="#">(H) OĞUZHAN  ÇAKIR</a>
        <a id="x_hakem" href="#">(Y) CANDAŞ ELBİL</a>
        <a id="x_hakem" href="#">(D) BATUHAN KOLAK</a>
        <a id="x_hakem" href="#">(V) SARPER BARIŞ SAKA</a>
        <a id="x_hakem" href="#">(A) IŞIL İNCE</a>
        <a id="x_hakem" href="#">(G) HALİS ÖZKAHYA</a>
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt">15:30</span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">ADANASPOR A.Ş.</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">ANKARA DEMİRSPOR</a>
        <a id="x_hakem" href="#">(H) EMRE KÜÇÜK</a>
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt">15:30</span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">MUĞLASPOR KULÜBÜ</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">ADANA 01 FUTBOL KULÜBÜ SK</a>
        <a id="x_hakem" href="#">(H) RAŞİT YORGANCILAR</a>
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt">18:00</span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">ERZİNCAN FUTBOL YATIRIMLARI A.Ş.</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">MARDİN 1969 SPOR</a>
        <a id="x_hakem" href="#">(H) MURAT KASAP</a>
        <div class="col-md-1 haftaninMaclariMaclarTarih"><center><asp:Label>
        08.03.2026
        </asp:Label><span style="font-size: 9.5pt"></span></center></div>
        <a id="x_hypEvSahibi" href="#" style="color:Black;">KCT 1461 TRABZON FK</a><a id="x_mac" href="#">2-1</a><a id="x_hypMisafir" href="#">YENİ MALATYASPOR</a>
        
        """;

    private static readonly RefereePages.Officials Cakir = new("Oğuzhan Çakır", "Sarper Barış Saka", "Işıl İnce");

    private static MatchSummary Match(int id, string home, string away, int hour, int minute = 0, string league = "Süper Lig") =>
        new(id, new DateTimeOffset(2026, 3, 8, hour, minute, 0, TimeSpan.FromHours(3)), league, "Turkey", home, away, "NS");

    // Hakemi ya da saati açıklanmamış maç atlanır; adlar Türkçe kurallarla yazılır.
    [Fact]
    public void Parse_ReadsRefereeVarAndAvar()
    {
        var listings = RefereePages.Parse(Page);

        Assert.Equal(4, listings.Count);
        Assert.Equal(new RefereePages.Listing(new DateTime(2026, 3, 8, 20, 0, 0), "FENERBAHÇE A.Ş.", "SAMSUNSPOR A.Ş.", Cakir), listings[0]);
        Assert.Equal(new RefereePages.Officials("Emre Küçük", null, null), listings[1].Officials);
        Assert.Empty(RefereePages.Parse("<html>bakım</html>"));
    }

    [Fact]
    public void Match_PrefersBothTeams_AndUsesEachRowOnce()
    {
        var officials = RefereePages.Match(RefereePages.Parse(Page),
        [
            Match(1, "Fenerbahçe", "Samsunspor", 20),
            Match(2, "Adanaspor", "Ankara Demirspor", 15, 30, "2. Lig"),
            Match(3, "Muğlaspor", "Adana 01 FK", 15, 30, "2. Lig"),
            Match(4, "24Erzincanspor", "Mardin BB", 18, league: "2. Lig"),
            Match(5, "Fenerbahçe U19", "Samsunspor U19", 20, league: "U19 Süper Lig"),    // Altyapı
            Match(6, "Samsunspor", "Göztepe", 16)                                        // Sayfada yok
        ]);

        Assert.Equal(new Dictionary<int, string> { [1] = "Oğuzhan Çakır", [2] = "Emre Küçük", [3] = "Raşit Yorgancılar", [4] = "Murat Kasap" },
            officials.ToDictionary(o => o.Key, o => o.Value.Referee));
    }

    // Aynı hakemin istatistikleri kalır; araştırma başkasını bulduysa atılır.
    [Theory]
    [InlineData("O. Çakır", 4.5, "Işıl İnce")]
    [InlineData("Halil Umut Meler", null, null)]
    public void WithOfficials_KeepsStatisticsOnlyOfTheSameReferee(string found, double? yellow, string? avar)
    {
        var report = AbsenceReport.PendingReport() with { Referee = new RefereeInfo(found, 10, 4.5, null, null, null, null, null, "Eski Var", "Işıl İnce") };

        var referee = RefereePages.WithOfficials(report, Cakir with { Avar = null }).Referee!;

        Assert.Equal(("Oğuzhan Çakır", yellow, "Sarper Barış Saka", avar, "tr"), (referee.Name, referee.YellowPerMatch, referee.Var, referee.Avar, referee.Country));
        Assert.Same(report, RefereePages.WithOfficials(report, null));
    }

    // windows-1254 sayfa bir kez okunur; eski atamalar korunur, başka ülkenin maçı için sayfa okunmaz.
    [Fact]
    public async Task FindAsync_ReadsThePageOnce_AndKeepsKnownAssignments()
    {
        var cache = new InMemoryRedisCacheService();
        await cache.SetAsync(CacheKeys.RefereePages, new Dictionary<int, RefereePages.Officials> { [9] = new("Yasin Kol", null, null) });
        var handler = new PageHandler(HttpStatusCode.OK);
        var pages = Create(cache, handler);

        Assert.Null(await pages.FindAsync(Match(1, "Arsenal", "Chelsea", 20) with { Country = "England" }));
        Assert.Equal(0, handler.Requests);
        Assert.Equal(Cakir, await pages.FindAsync(Match(1, "Fenerbahçe", "Samsunspor", 20)));
        Assert.Equal("Yasin Kol", (await pages.FindAsync(Match(9, "Konyaspor", "Kasımpaşa", 16)))?.Referee);
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task FindAsync_WhenThePageFails_ReturnsKnownAssignments()
    {
        var cache = new InMemoryRedisCacheService();
        await cache.SetAsync(CacheKeys.RefereePages, new Dictionary<int, RefereePages.Officials> { [1] = Cakir });

        Assert.Equal(Cakir, await Create(cache, new PageHandler(HttpStatusCode.ServiceUnavailable)).FindAsync(Match(1, "Fenerbahçe", "Samsunspor", 20)));
    }

    private static RefereePages Create(IRedisCacheService cache, PageHandler handler)
    {
        var odds = new Mock<IOddsProvider>();
        odds.Setup(o => o.GetMatchesAsync(new DateOnly(2026, 3, 8), It.IsAny<CancellationToken>())).ReturnsAsync([Match(1, "Fenerbahçe", "Samsunspor", 20)]);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Returns(new DateTimeOffset(2026, 3, 7, 10, 0, 0, TimeSpan.Zero));

        return new RefereePages(http.Object, new ServiceCollection().AddSingleton(odds.Object).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            cache, new ConfigurationBuilder().Build(), Options.Create(new OddsProviderOptions { ApiKey = "test" }), NullLogger<RefereePages>.Instance, clock.Object);
    }

    private sealed class PageHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;

            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new ByteArrayContent(CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetBytes(Page))
            });
        }
    }
}
