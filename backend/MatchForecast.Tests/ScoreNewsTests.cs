using MatchForecast.Api.Services.Absences;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatchForecast.Tests;

/// <summary>
/// Haber sitelerinden yapay zeka skorları (ScoreNews, PublishedScores.Scores).
/// </summary>
public class ScoreNewsTests
{
    private const string List = "https://www.haber.example/sitemap/news.xml";
    private const string Article = "https://www.haber.example/spor/yapay-zeka-derbi-tahmini-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.FromHours(3));

    private static MatchSummary Match(string home = "Fenerbahçe", string away = "Trabzonspor") =>
        new(1, new DateTimeOffset(2026, 12, 13, 20, 0, 0, TimeSpan.FromHours(3)), "Süper Lig", "Turkey", home, away, "NS");

    private static string Page(string body, string title = "Yapay zeka tahmin etti: Fenerbahçe - Trabzonspor") =>
        $"""
        <html><head><title>{title}</title><meta property="article:published_time" content="2026-12-13T10:00:00+03:00">
        <meta property="og:site_name" content="Haber"></head><body>{body}</body></html>
        """;

    private static string Scores(string body, MatchSummary? match = null, string title = "Yapay zeka tahmin etti: Fenerbahçe - Trabzonspor") =>
        string.Join(", ", PublishedScores.Scores(PublishedScores.Article(Page(body, title), new Uri(Article))!, match ?? Match()).Select(s => $"{s.Provider} {s.Home}-{s.Away}"));

    [Theory]
    [InlineData("ChatGPT: Fenerbahçe 2-1 kazanır. Gemini: 2-2. Grok'un tahmini: Fenerbahçe ev sahibi avantajıyla kazanır: 3-1. Kumru: Fenerbahçe 0-3 Trabzonspor", "GPT 2-1, Gemini 2-2, Grok 3-1, Kumru 0-3")]
    // Kazanan başta yazılmışsa çevrilir.
    [InlineData("Claude: Trabzonspor 2-1 kazanır", "Claude 1-2")]
    [InlineData("ChatGPT: Trabzonspor 2-1 Fenerbahçe", "GPT 1-2")]
    // Adı "Cloud" yazılan Claude; yalnızca haberde Claude da geçiyorsa.
    [InlineData("ChatGPT, Grok ve Claude'a sorduk. Grok: 1-1. Cloud: Karşılaşma 0-0 biter", "Claude 0-0, Grok 1-1")]
    [InlineData("Cloud: Karşılaşma 0-0 biter", "")]
    // İlk yarının ve geçmiş maçın skoru tahmin değildir.
    [InlineData("ChatGPT: İlk yarı 1-0, maç sonucu Fenerbahçe 2-0 Trabzonspor", "GPT 2-0")]
    [InlineData("Gemini, geçen hafta alınan 4-1'lik yenilgiyi hatırlatıyor. Gemini'nin tahmini: 1-1", "Gemini 1-1")]
    // Hangi takımın golü olduğu belli olmayan yazım alınmaz.
    [InlineData("ChatGPT: sarı-lacivertliler 2-1 kazanır", "")]
    [InlineData("ChatGPT: Trabzonspor 1-2 kaybeder", "")]
    [InlineData("ChatGPT: Fenerbahçe karşısında bordo-mavililer 2-1 kazanır", "")]
    [InlineData("ChatGPT: 2-1. Grok: 1-1. ChatGPT: 3-0", "Grok 1-1")]
    public void ReadsScores_WithoutAClaim(string body, string expected) => Assert.Equal(expected, Scores(body));

    [Fact]
    public void PrefersScoreWithTeamNames() =>
        Assert.Equal("Claude 1-2", Scores("Claude’un tahmini: 2-1. Claude’un skor tahmini: Gençlerbirliği 1-2 Galatasaray", Match("Gençlerbirliği", "Galatasaray"),
            "Yapay zeka Gençlerbirliği-Galatasaray maçı için tahminlerini yaptı"));

    [Fact]
    public void Links_KeepOnlyFootballNewsAboutAi()
    {
        const string sitemap = """
            <urlset><url><loc>https://a.example/teknoloji/yapay-zeka-calisanlari</loc><news:title>Yapay zeka çalışanları</news:title></url>
            <url><loc>https://a.example/haber/1</loc><news:title><![CDATA[ Yapay zekâ Süper Lig şampiyonunu açıkladı ]]></news:title></url>
            <url><loc>https://a.example/spor/derbi-2</loc><news:title>Derbinin hakemi belli oldu</news:title></url>
            <url><loc>https://a.example/spor/chatgpt-fenerbahce-trabzonspor-macini-tahmin-etti</loc></url></urlset>
            """;

        Assert.Equal([new ScoreNews.Link("https://a.example/haber/1", false), new ScoreNews.Link("https://a.example/spor/chatgpt-fenerbahce-trabzonspor-macini-tahmin-etti", true)],
            ScoreNews.Links(sitemap, new Uri(List)));
        Assert.Equal([new ScoreNews.Link("https://a.example/futbol/skor-3", true)],
            ScoreNews.Links("""<a class="x" href="/futbol/skor-3" title="y"><img src="z"><b>Yapay zekadan</b> skor tahmini</a><a href="/futbol/4">Maç sonucu</a>""", new Uri("https://a.example/etiket")));
    }

    [Fact]
    public async Task Find_OpensEachArticleOnce_AndReadsSitesAtMostEveryHalfHour()
    {
        var pages = new Pages();
        var cache = new InMemoryRedisCacheService();
        var news = News(pages, cache, List);

        var first = await news.FindAsync(Match());
        var second = await news.FindAsync(Match());

        Assert.Equal([new AiScore(AiScore.Gpt, 2, 1, "Haber", Article)], first);
        Assert.Equal(first, second);
        Assert.Equal([List, Article], pages.Asked);

        await cache.RemoveAsync(CacheKeys.ScoreNewsChecked);
        await news.FindAsync(Match());

        Assert.Equal([List, Article, List], pages.Asked);
        Assert.Empty(await news.FindAsync(Match("Beşiktaş", "Göztepe")));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData(List, 9)]
    [InlineData(List, -1)]
    public async Task Find_DoesNotReadSites_WhenOffOrMatchIsNotNear(string addresses, int daysAhead)
    {
        var pages = new Pages();

        Assert.Empty(await News(pages, new InMemoryRedisCacheService(), addresses).FindAsync(Match() with { Kickoff = Now.AddDays(daysAhead).AddHours(1) }));
        Assert.Empty(pages.Asked);
    }

    [Fact]
    public void Merge_KeepsKnownScore_AndCardOrder()
    {
        var own = new AiScore(AiScore.Gemini, 1, 0);

        Assert.Equal([new AiScore(AiScore.Gpt, 2, 1), own, new AiScore(AiScore.Kumru, 0, 3)],
            ScoreNews.Merge([own], [new AiScore(AiScore.Kumru, 0, 3), new AiScore(AiScore.Gemini, 2, 2), new AiScore(AiScore.Gpt, 2, 1)]));
        Assert.Empty(ScoreNews.Merge(null, []));
    }

    private static ScoreNews News(IPublishedScoreChecker pages, IRedisCacheService cache, string addresses) =>
        new(pages, cache, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ScoreNews:Pages"] = addresses }).Build(),
            NullLogger<ScoreNews>.Instance, new Clock());

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    private sealed class Pages : IPublishedScoreChecker
    {
        public List<string> Asked { get; } = [];

        public Task<IReadOnlyList<AiScore>> VerifyAsync(MatchSummary match, IReadOnlyList<PublishedScoreClaim> claims, IReadOnlyList<string> searchPages, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AiScore>>([]);

        public Task<IReadOnlyList<NewsPage>> ReadAsync(IReadOnlyList<string> urls, CancellationToken cancellationToken)
        {
            Asked.AddRange(urls);

            return Task.FromResult<IReadOnlyList<NewsPage>>(urls.Select(u => new NewsPage(u, new Uri(u), u == List
                ? $"<urlset><url><loc>{Article}</loc><news:title>Yapay zeka derbiyi tahmin etti</news:title></url></urlset>"
                : Page("ChatGPT: Fenerbahçe 2-1 kazanır"))).ToList());
        }
    }
}
