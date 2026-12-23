using System.Net;
using MatchForecast.Api.Services.Matches;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace MatchForecast.Tests;

// Türkiye liglerinin teknik direktörleri Transfermarkt'ın lig sayfalarından (CoachPages).
public class CoachPagesTests
{
    private static readonly DateOnly Today = new(2026, 12, 23);

    private static string Club(string name) => $"""<a title="{name}" href="/x/startseite/verein/1"><img src="i.png" title="{name}" /></a>""";

    private static string Row(string coach, string club, string tenure, string? former = null) => $"""
        <tr class="odd">
        <td><table class=inline-table><tr><td rowspan=2><a href="#"><img title="{coach}" /></a></td><td class=hauptlink><a title="{coach}" id="7" href="/x/profil/trainer/7">{coach}</a></td></tr><tr><td>53 yaşında</td></tr></table></td>
        <td>{Club(club)}</td><td>{(former is null ? "" : Club(former))}</td><td class="rechts">{tenure} </td></tr>
        """;

    // Sayfanın sonundaki kulüp bağlantıları son satıra karışmamalı.
    private static readonly string Page = "<h2> Güncel teknik direktörler </h2><table><tbody>"
        + Row("&#220;mit &#214;zat", "Erzincanspor", "07 gün") + Row("Okan Buruk", "Galatasaray SK", "04 yıl 05 ay 22 gün")
        + string.Concat(Enumerable.Range(1, 8).Select(i => Row($"Hoca {i}", $"Kulüp{i} FK", "01 ay 02 gün")))
        + "</tbody></table><h2> Görevinden alınan teknik direktörler </h2><table><tbody>"
        + Row("Eski Hoca", "Kulüpsüz", "03 ay 18 gün", "Erzincanspor") + Row("Giden Hoca", "Kulüpsüz", "02 ay 21 gün", "Hatayspor")
        + "</tbody></table>" + Club("Elazığspor") + Club("Elazığspor");

    [Fact]
    public void Parse_ReadsCoachClubAndStartDay_AndMarksClubsWithoutCoach()
    {
        var entries = CoachPages.Parse(Page, Today);

        Assert.Equal(11, entries.Count);
        Assert.Equal(new CoachPages.Entry("Erzincanspor", "Ümit Özat", new DateOnly(2026, 12, 16), 7, Today), entries[0]);
        Assert.Equal(new DateOnly(2022, 7, 1), entries[1].Since);
        Assert.Equal(new CoachPages.Entry("Hatayspor", null, Today, null, Today), entries[^1]);
        Assert.Empty(CoachPages.Parse("<html>bakım</html>", Today));
    }

    [Theory]
    [InlineData("Besiktas", "Turkey", "Beşiktaş JK")]
    [InlineData("Rizespor", "Turkey", "Çaykur Rizespor")]
    [InlineData("Başakşehir", "Turkey", "İstanbul Başakşehir FK")]
    [InlineData("Istanbulspor", "Turkey", "İstanbulspor")]
    [InlineData("Bodrumspor", "Turkey", "Bodrum FK")]
    [InlineData("24 Erzincanspor", "Turkey", "Erzincanspor")]
    [InlineData("Konyaspor", "Turkey", "Konyaspor")]
    [InlineData("1922 Konyaspor", "Turkey", null)]
    [InlineData("Beşiktaş U19", "Turkey", null)]
    [InlineData("Adanaspor", "Turkey", null)]
    [InlineData("Beşiktaş", "World", "Beşiktaş JK")]
    [InlineData("Rizespor", "World", null)]
    public void Find_MatchesClubNamesStrictly(string team, string country, string? expected)
    {
        string[] clubs = ["Beşiktaş JK", "Çaykur Rizespor", "İstanbul Başakşehir FK", "İstanbulspor", "Bodrum FK", "Erzincanspor", "Konyaspor", "Adana Demirspor"];
        var entries = clubs.Select(c => new CoachPages.Entry(c, "Hoca", new DateOnly(2026, 1, 1), 1, Today)).ToList();

        Assert.Equal(expected, CoachPages.Find(entries, team, country, Today)?.Club);
    }

    // Hoca ayrılınca ad boş, yenisi gelince yeni ad; eski maçlar kendi hocasını gösterir.
    [Fact]
    public void Merge_KeepsEarlierCoaches_AndFindUsesTheOneOfTheMatchDay()
    {
        CoachPages.Entry At(string? coach, int month, int day) => new("Takım", coach, new DateOnly(2027, month, day), 1, new DateOnly(2027, month, day));
        var entries = CoachPages.Merge([], [At("Birinci", 1, 1)]);
        entries = CoachPages.Merge(entries, [At("Birinci", 1, 31)]);
        entries = CoachPages.Merge(entries, [At(null, 2, 1)]);
        entries = CoachPages.Merge(entries, [At("İkinci", 2, 5)]);
        CoachPages.Entry? On(int month, int day) => CoachPages.Find(entries, "Takım", "Turkey", new DateOnly(2027, month, day));

        Assert.Equal(3, entries.Count);
        Assert.Null(CoachPages.Find(entries, "Takım", "Turkey", new DateOnly(2026, 12, 31)));
        Assert.Equal("Birinci", On(1, 20)!.Coach);
        Assert.True(On(2, 3) is { Coach: null });
        Assert.Equal("İkinci", On(2, 10)!.Coach);
        Assert.Null(On(3, 1)); // 14 gündür sayfada görülmedi
    }

    [Fact]
    public async Task FindAsync_ReadsEachPageOnce_AndKeepsKnownCoachesWhenPagesFail()
    {
        var cache = new InMemoryRedisCacheService();
        var match = new MatchSummary(1, new DateTimeOffset(2026, 12, 22, 20, 30, 0, TimeSpan.FromHours(3)), "Cup", "Turkey", "Fenerbahçe", "24 Erzincanspor", "FT");
        var handler = new PageHandler(HttpStatusCode.OK);
        var pages = Create(cache, handler);

        Assert.Equal("Ümit Özat", (await pages.FindAsync(match, "24 Erzincanspor"))!.Coach);
        Assert.Null(await pages.FindAsync(match, "Fenerbahçe"));
        Assert.Null(await pages.FindAsync(match with { Kickoff = match.Kickoff.AddDays(-9) }, "24 Erzincanspor"));
        Assert.Equal(7, await pages.TransfermarktIdAsync("Umit Ozat"));
        Assert.Equal(4, handler.Requests);

        await cache.RemoveAsync(CacheKeys.CoachPagesChecked);
        Assert.Equal("Ümit Özat", (await Create(cache, new PageHandler(HttpStatusCode.Forbidden)).FindAsync(match, "24 Erzincanspor"))!.Coach);
    }

    private static CoachPages Create(IRedisCacheService cache, PageHandler handler)
    {
        var http = new Mock<IHttpClientFactory>();
        http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Returns(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));

        return new CoachPages(http.Object, cache, new ConfigurationBuilder().Build(), Options.Create(new OddsProviderOptions { ApiKey = "test" }),
            NullLogger<CoachPages>.Instance, clock.Object);
    }

    private sealed class PageHandler(HttpStatusCode status) : HttpMessageHandler
    {
        private int _requests;

        public int Requests => _requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);

            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(Page) });
        }
    }
}
