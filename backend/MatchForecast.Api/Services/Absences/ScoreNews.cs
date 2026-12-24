using System.Net;
using System.Text.RegularExpressions;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Api.Services.Matches;
using MatchForecast.Common.Extensions;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

/*
 * Haber sitelerindeki yapay zeka skorları (GPT, Gemini, Claude, Grok, Kumru); Google araması ve AI çağrısı yoktur.
 * - Sitelerin haber listeleri (site haritası ya da "yapay zeka" etiketi) en sık RefreshInterval'de bir, başlamamış bir maç açılırken okunur. Site haritaları son iki günü kapsar.
 * - Başlığında ya da adresinde yapay zeka ve futbol geçen yeni haberler bir kez açılır (bir okumada en çok MaxArticles); skor aranan kısmı saklanır. Kayıt V2 ile ortaktır (ScoreNews.java).
 * - Haberin hangi maçın olduğuna ve yazan skora PublishedScores karar verir.
 * - Maçı açan kullanıcı en çok WaitFor bekler; okuma arka planda sürer, sonucu bir sonraki açılışta görünür.
 * - Adresler ScoreNews:Pages (virgülle ayrılır); boşsa okunmaz. Fail-open: okunamayan site ötekileri etkilemez.
 */
/// <summary>
/// Haber sitelerini okuyup maçın yapay zeka skorlarını bulur.
/// </summary>
/// <param name="pages">Yalnızca açık internete bağlanan sayfa okuyucu.</param>
/// <param name="cache">Bulunan haberler.</param>
/// <param name="configuration">Site adresleri.</param>
/// <param name="logger">Günlükleyici.</param>
/// <param name="clock">Saat.</param>
public sealed partial class ScoreNews(IPublishedScoreChecker pages, IRedisCacheService cache, IConfiguration configuration, ILogger<ScoreNews> logger, TimeProvider clock)
{
    public const string DefaultPages =
        "https://www.aspor.com.tr/sitemap/news.xml,https://www.fotomac.com.tr/sitemap/news.xml,https://www.sabah.com.tr/sitemap/news.xml,"
        + "https://www.takvim.com.tr/sitemap/news.xml,https://ajansspor.com/sitemap/news,https://www.sporx.com/sitemaps/GoogleNewsSitemap.php,"
        + "https://www.ntvspor.net/sitemaps/news-sitemap.xml,https://www.gzt.com/sitemap/news-sitemap,https://www.yenisafak.com/sitemap/news-sitemap,"
        + "https://www.sozcu.com.tr/feeds/sitemapgooglenews,https://www.haberturk.com/sitemap_google_news.xml,https://www.haberler.com/sitemap_google_news.xml,"
        + "https://www.haberler.com/spor_sitemap.xml,https://www.mynet.com/sitemaps/news/GoogleNews.xml,https://www.internethaber.com/googlenews.xml,"
        + "https://www.aksam.com.tr/xml/HaberSiteMap.xml,https://www.star.com.tr/sitemap-news.asp,https://www.turkiyegazetesi.com.tr/sitemap/google-news-sitemap,"
        + "https://www.yeniankara.com.tr/export/newsmap,https://www.cumhuriyet.com.tr/sitemaps/news.xml,https://www.fanatik.com.tr/haberleri/yapay-zeka,"
        + "https://www.milliyet.com.tr/haberleri/yapay-zeka,https://www.hurriyet.com.tr/haberleri/yapay-zeka,https://www.cnnturk.com/haberleri/yapay-zeka";

    private const int MaxArticles = 12;
    private const int MaxStored = 80;
    private const int MaxText = 8000;
    private const int KeepDays = 30;
    // Skor yazmayan ya da bundan eski haber yalnızca yeniden açılmasın diye saklanır.
    private const int KeepEmptyDays = 8;
    // Bu kadar gün sonraki maçın haberi henüz çıkmaz.
    private const int DaysAhead = 7;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan WaitFor = TimeSpan.FromSeconds(3);
    private static readonly string[] Order = [AiScore.Gpt, AiScore.Gemini, AiScore.Claude, AiScore.Grok, AiScore.Kumru];

    /// <summary>
    /// Maçın haberlerdeki skorları; hiçbir zaman exception fırlatmaz.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <returns>Model başına en çok bir skor, kaynağıyla.</returns>
    public async Task<IReadOnlyList<AiScore>> FindAsync(MatchSummary match)
    {
        try
        {
            var articles = await cache.GetAsync<List<ScoreArticle>>(CacheKeys.ScoreNews) ?? [];
            var addresses = (configuration["ScoreNews:Pages"] ?? DefaultPages).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var now = clock.GetUtcNow();
            // Siteleri aynı anda tek istek okur; diğerleri bilinen haberlerle devam eder.
            if (addresses.Length > 0 && match.Kickoff > now && match.Kickoff < now.AddDays(DaysAhead) && await cache.TryLockAsync(CacheKeys.ScoreNewsChecked, RetryInterval))
            {
                var refresh = RefreshAsync(articles, addresses);
                if (await Task.WhenAny(refresh, Task.Delay(WaitFor)) == refresh)
                    articles = await refresh;
            }

            return articles.Aggregate((IReadOnlyList<AiScore>)[], (found, article) => Merge(found, PublishedScores.Scores(article, match)));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "AI score news for fixture {FixtureId} could not be read.", match.Id);

            return [];
        }
    }

    /// <summary>
    /// Bilinen skorlara, skoru olmayan modellerinkini ekler.
    /// </summary>
    /// <param name="known">Bilinen skorlar; aynı modelde bunlar geçerlidir.</param>
    /// <param name="found">Eklenecek skorlar.</param>
    /// <returns>Kartın sırasıyla skorlar.</returns>
    public static IReadOnlyList<AiScore> Merge(IReadOnlyList<AiScore>? known, IReadOnlyList<AiScore> found) =>
        (known ?? []).Concat(found).DistinctBy(s => s.Provider).OrderBy(s => Array.IndexOf(Order, s.Provider)).ToList();

    // İsteğin iptali okumayı durdurmaz; hata olursa bilinen haberler kalır.
    private async Task<List<ScoreArticle>> RefreshAsync(List<ScoreArticle> known, IReadOnlyList<string> addresses)
    {
        try
        {
            var lists = await pages.ReadAsync(addresses, CancellationToken.None);
            var opened = known.Select(a => a.Link).ToHashSet();
            var links = lists.SelectMany(l => Links(l.Html, l.Address)).Distinct().Where(l => !opened.Contains(l.Url))
                .OrderByDescending(l => l.AboutMatch).Select(l => l.Url).Distinct().Take(MaxArticles).ToList();

            var today = IstanbulTime.LocalDate(clock.GetUtcNow());
            var read = (await pages.ReadAsync(links, CancellationToken.None)).Select(p => Stored(p, today)).ToList();
            var articles = read.Concat(known).Where(a => IsKept(a, today)).Take(MaxStored).ToList();
            await cache.SetAsync(CacheKeys.ScoreNews, articles, TimeSpan.FromDays(KeepDays));
            if (lists.Count > 0)
                await cache.SetAsync(CacheKeys.ScoreNewsChecked, true, RefreshInterval);

            logger.LogInformation("AI score news read: {Sites} of {Asked} sites, {Opened} new articles, {WithModels} naming a model.",
                lists.Count, addresses.Count, read.Count, read.Count(a => a.Text.Length > 0));

            return articles;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "News sites could not be read; known articles are used.");

            return known;
        }
    }

    private static ScoreArticle Stored(NewsPage page, DateOnly today)
    {
        var article = PublishedScores.Article(page.Html, page.Address, page.Asked);

        // Eski haber de yalnızca yeniden açılmasın diye saklanır: etiket sayfaları aylar öncesini de listeler.
        return article is { Text.Length: > 0 } && string.CompareOrdinal(article.Published, $"{today.AddDays(-KeepEmptyDays):yyyy-MM-dd}") >= 0
            ? article with { Text = article.Text[..Math.Min(article.Text.Length, MaxText)] }
            : new ScoreArticle(page.Asked, page.Address.AbsoluteUri, "", $"{today:yyyy-MM-dd}", "", "");
    }

    private static bool IsKept(ScoreArticle article, DateOnly today) =>
        DateOnly.TryParse(article.Published, System.Globalization.CultureInfo.InvariantCulture, out var published)
        && published >= today.AddDays(article.Text.Length > 0 ? -KeepDays : -KeepEmptyDays);

    /// <summary>
    /// Listedeki bir haber.
    /// </summary>
    /// <param name="Url">Adresi.</param>
    /// <param name="AboutMatch">Başlığında maç, skor ya da derbi geçiyor; önce bunlar açılır.</param>
    public sealed record Link(string Url, bool AboutMatch);

    /// <summary>
    /// Haber listesindeki yapay zeka ve futbol haberleri.
    /// </summary>
    /// <param name="text">Site haritası, RSS ya da haberlerin listelendiği sayfa.</param>
    /// <param name="page">Listenin adresi.</param>
    /// <returns>Haberler, listedeki sırayla.</returns>
    public static IReadOnlyList<Link> Links(string text, Uri page) =>
        Entries(text, page).Where(e => AiPattern().IsMatch(e.Words) && FootballPattern().IsMatch(e.Words)).Select(e => new Link(e.Url, MatchPattern().IsMatch(e.Words))).ToList();

    /// <summary>
    /// Haber listesindeki bütün haberler.
    /// </summary>
    /// <param name="text">Site haritası, RSS ya da haberlerin listelendiği sayfa.</param>
    /// <param name="page">Listenin adresi.</param>
    /// <returns>Haberler, listedeki sırayla.</returns>
    public static IReadOnlyList<MatchNewsLink> Entries(string text, Uri page)
    {
        var rows = EntryPattern().Matches(text).Select(e => (Url: UrlPattern().Match(e.Value).Groups["url"].Value, Title: TitlePattern().Match(e.Value).Groups["title"].Value)).ToList();
        if (rows.Count == 0)
            rows = AnchorPattern().Matches(text).Select(a => (Url: a.Groups["url"].Value, Title: a.Groups["title"].Value)).ToList();

        var entries = new List<MatchNewsLink>();
        foreach (var (url, title) in rows)
        {
            if (Uri.TryCreate(page, WebUtility.HtmlDecode(url.Trim()), out var address) && address.Scheme is ("http" or "https"))
                entries.Add(new MatchNewsLink(address.AbsoluteUri, string.Join(' ', TeamMentions.Tokens($"{address.AbsolutePath} {WebUtility.HtmlDecode(TagPattern().Replace(title, " "))}"))));
        }

        return entries;
    }

    [GeneratedRegex(@"<(url|item)\b.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 2000)]
    private static partial Regex EntryPattern();

    [GeneratedRegex(@"<(?:loc|link)>\s*(?:<!\[CDATA\[)?\s*(?<url>[^<\]\s]+)", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"<(?:news:)?title>\s*(?:<!\[CDATA\[)?(?<title>.*?)(?:\]\]>)?\s*</", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex TitlePattern();

    [GeneratedRegex("""<a\b[^>]*\bhref\s*=\s*["'](?<url>[^"'#]+)["'][^>]*>(?<title>.*?)</a>""", RegexOptions.IgnoreCase | RegexOptions.Singleline, 2000)]
    private static partial Regex AnchorPattern();

    [GeneratedRegex("<[^>]*>", RegexOptions.None, 1000)]
    private static partial Regex TagPattern();

    // Aksansız, küçük harfli sözcüklerde aranır.
    [GeneratedRegex(@"\b(?:yapay ?zek|chatgpt|gpt|gemini|claude|grok|kumru)", RegexOptions.None, 1000)]
    private static partial Regex AiPattern();

    [GeneratedRegex(@"\b(?:spor|futbol|super lig|kupa|tahmin|skor|derbi|mac(?:i|a|in|ini|inin|inda|lar\w*)?\b)", RegexOptions.None, 1000)]
    private static partial Regex FootballPattern();

    [GeneratedRegex(@"\b(?:skor|derbi|mac(?:i|a|in|ini|inin|inda|lar\w*)?\b)", RegexOptions.None, 1000)]
    private static partial Regex MatchPattern();
}
