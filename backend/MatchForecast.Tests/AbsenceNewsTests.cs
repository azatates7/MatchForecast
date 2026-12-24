using MatchForecast.Api.Services.Absences;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatchForecast.Tests;

/// <summary>
/// Maç önü haberlerinden eksik oyuncular (AbsenceNews).
/// </summary>
public class AbsenceNewsTests
{
    private const string List = "https://www.haber.example/sitemap/news.xml";
    private const string Preview = "https://www.haber.example/spor/besiktas-eskisehirspor-muhtemel-11-ler-1";

    private static readonly MatchSummary Match = new(1, new DateTimeOffset(2026, 12, 24, 20, 30, 0, TimeSpan.FromHours(3)), "Türkiye Kupası", "Turkey", "Beşiktaş", "Eskişehirspor", "NS");

    private static readonly Dictionary<string, IReadOnlyList<SquadPlayer>> Squads = new()
    {
        ["Beşiktaş"] =
        [
            new(1, "L. Trossard", "Attacker", 11, null), new(2, "E. Agbadou", "Defender", 4, null), new(3, "T. Bulut", "Defender", 22, null),
            new(4, "M. Rashica", "Attacker", 7, null), new(5, "Ersin Destanoğlu", "Goalkeeper", 30, null), new(6, "Talisca", "Midfielder", 94, null),
            new(7, "A. Yılmaz", "Midfielder", 8, null)
        ],
        ["Eskişehirspor"] = [new(20, "A. Dereli", "Defender", 3, null), new(21, "B. Yılmaz", "Attacker", 9, null), new(22, "A. Yıldırım", "Attacker", 10, null)]
    };

    private static string Page(string body, string title = "Beşiktaş - Eskişehirspor muhtemel 11'ler") =>
        $"""
        <html><head><title>{title}</title><meta property="article:published_time" content="2026-12-23T10:00:00+03:00">
        <meta property="og:site_name" content="Haber"></head><body><p>{body}</p></body></html>
        """;

    private static string Found(string body) =>
        string.Join(", ", AbsenceNews.Report([PublishedScores.Article(Page(body), new Uri(Preview))! with { Text = AbsenceNews.Text(Page(body)) }], Match, Squads)
            .Players.Select(p => $"{p.PlayerId} {p.Status}"));

    [Theory]
    [InlineData("Siyah-beyazlılarda sakatlıkları süren Leandro Trossard ve Emmanuel Agbadou, Eskişehirspor maçında da formasından uzak kalacak.", "1 Injured, 2 Injured")]
    [InlineData("Siyah-beyazlı takımda Trossard ve Agbadou, sakatlıkları sebebiyle mücadelede görev alamayacak.", "1 Injured, 2 Injured")]
    [InlineData("Sakatlıkları süren <strong>Leandro Trossard</strong> ve Emmanuel Agbadou takımdaki yerlerini alamayacak.", "1 Injured, 2 Injured")]
    [InlineData("Belçikalı Trossard'dan yararlanamayacak Italiano'nun planı hazır. Beşiktaş, Agbadou'dan yararlanamayacak.", "2 Injured|NotInSquad")]
    // Gerekçe her oyuncunun önünde ayrı yazar.
    [InlineData("Sakatlığı süren Trossard 'nun yanı sıra kart cezalısı Agbadou ile izinli Rashica karşılaşmada forma giyemeyecek.", "1 Injured, 2 Suspended, 4 NotInSquad")]
    [InlineData("Bademcik iltihabı geçiren Talisca maçta forma giyemiyor.", "6 Injured")]
    // Listeler.
    [InlineData("Sakatlar: Agbadou, Trossard, Taylan Bulut (Şüpheli) Cezalılar: Mehmet Rashica</p><p>Sakatlar: Ahmet Dereli</p><p>Cezalılar: Yok", "2 Injured, 1 Injured, 3 Doubtful, 4 Suspended, 20 Injured")]
    [InlineData("Beşiktaş'ta eksikler:</p><p>L. Trossard, Milot Rashica", "1 NotInSquad, 4 NotInSquad")]
    // Aynı soyadlı iki oyuncudan adı tutan; yalnızca soyadı yazıyorsa hiçbiri.
    [InlineData("Sakatlığı süren Burak Yılmaz forma giyemeyecek.", "21 Injured")]
    [InlineData("Sakatlığı süren Yılmaz forma giyemeyecek.", "")]
    [InlineData("Sakatlığı süren Orkun Trossard forma giyemeyecek.", "")]
    // Dönenler, belirsizler, başka maçlar ve cümlenin öznesi olmayanlar eksik değildir.
    [InlineData("Sakatlığını atlatan Trossard kadroda yer alacak.", "")]
    [InlineData("Trossard'ın forma giyemeyeceği maçta Rashica ilk 11'de başlayacak.", "")]
    [InlineData("Trossard'ın yerine Rashica oynayacak, Trossard'ın sakatlığı sürüyor.", "")]
    [InlineData("Sakatlığı süren Trossard'ın sahada olması beklenmiyor.", "")]
    [InlineData("Cezalı Trossard, Göztepe karşısında görev alamayacak.", "")]
    [InlineData("Rashica ilk 11'de başlarken sakat Trossard forma giyemeyecek.", "1 Injured")]
    [InlineData("Sakat Trossard forma giyemeyecek, Rashica ilk 11'de başlayacak.", "1 Injured")]
    [InlineData("Trossard, sakatlığı nedeniyle son iki maçta forma giyemedi.", "")]
    public void ReadsOnlyClearAbsences(string body, string expected)
    {
        var found = Found(body);

        // "Yararlanamayacak" cümlesinde gerekçe yazmıyorsa durum kadro dışıdır.
        Assert.Contains(found, expected.Contains('|') ? new[] { "2 NotInSquad", "1 NotInSquad, 2 NotInSquad" } : [expected]);
    }

    [Fact]
    public async Task Find_OpensOnlyThisMatchsNews_Once()
    {
        var pages = new Pages();
        var cache = new InMemoryRedisCacheService();
        var news = new AbsenceNews(pages, cache, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ScoreNews:Pages"] = List }).Build(), NullLogger<AbsenceNews>.Instance);

        var first = await news.FindAsync(Match, Squads, CancellationToken.None);
        var second = await news.FindAsync(Match, Squads, CancellationToken.None);

        Assert.Equal([1], first.Players.Select(p => p.PlayerId!.Value));
        Assert.Equal([new AbsenceSource("Haber", Preview)], first.Sources);
        Assert.Equal(first.Players, second.Players);
        Assert.Equal([List, Preview], pages.Asked);
        Assert.NotNull(await cache.GetAsync<List<ScoreArticle>>(CacheKeys.AbsenceNews(1)));
    }

    private sealed class Pages : IPublishedScoreChecker
    {
        public List<string> Asked { get; } = [];

        public Task<IReadOnlyList<AiScore>> VerifyAsync(MatchSummary match, IReadOnlyList<PublishedScoreClaim> claims, IReadOnlyList<string> searchPages, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<NewsPage>> ReadAsync(IReadOnlyList<string> urls, CancellationToken cancellationToken)
        {
            Asked.AddRange(urls);

            return Task.FromResult<IReadOnlyList<NewsPage>>(urls.Select(u => new NewsPage(u, new Uri(u), u == List
                ? $"""
                  <urlset><url><loc>{Preview}</loc></url><url><loc>https://www.haber.example/spor/besiktas-eskisehirspor-u19-maci</loc></url>
                  <url><loc>https://www.haber.example/spor/besiktas-goztepe-maci</loc></url><url><loc>https://www.haber.example/ekonomi/altin</loc></url></urlset>
                  """
                : Page("Sakatlığı süren Trossard forma giyemeyecek."))).ToList());
        }
    }
}
