using System.Net.Http.Headers;
using System.Text;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

public interface IPublishedScoreChecker
{
    /// <summary>
    /// Modelin yazdığı skorları haber sayfalarında arar. Hiçbir zaman exception fırlatmaz.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="claims">Aranan skorlar.</param>
    /// <param name="searchPages">Google aramasının döndürdüğü sayfalar; skor modelin yazdığı adreste bulunamazsa bunlara bakılır.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Sayfada bulunan skorlar, model başına en çok bir tane.</returns>
    Task<IReadOnlyList<AiScore>> VerifyAsync(MatchSummary match, IReadOnlyList<PublishedScoreClaim> claims, IReadOnlyList<string> searchPages, CancellationToken cancellationToken);

    /// <summary>
    /// Sayfaları açar (haber, haber listesi, site haritası). Hiçbir zaman exception fırlatmaz.
    /// </summary>
    /// <param name="urls">Adresler.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Açılabilen sayfalar.</returns>
    Task<IReadOnlyList<NewsPage>> ReadAsync(IReadOnlyList<string> urls, CancellationToken cancellationToken);
}

/// <summary>
/// Açılan sayfa.
/// </summary>
/// <param name="Asked">İstenen adres.</param>
/// <param name="Address">Yönlendirmelerden sonraki adres.</param>
/// <param name="Html">Sayfanın (en çok 2 MB) içeriği; HTML ya da XML.</param>
public sealed record NewsPage(string Asked, Uri Address, string Html);

/*
 * Haber sayfalarını açar; skorun sayfada yazıp yazmadığına PublishedScores karar verir.
 * - SourceLinkChecker ile aynı SSRF koruması: yalnızca http / https ve varsayılan port, yerel / özel IP'ye bağlanılmaz. Yönlendirme elle izlenir (en çok MaxRedirects); her adım yeniden denetlenir.
 * - Sayfanın en çok MaxBytes'ı okunur, en çok MaxParallel sayfa aynı anda açılır; açılamayan sayfanın skoru gösterilmez.
 * - Her sayfa bir araştırmada bir kez açılır; sonuç araştırma raporuyla önbellekte kalır.
 */
/// <summary>
/// Yapay zeka skorlarını yayımlandıkları haberde doğrular.
/// </summary>
/// <param name="http">Yalnızca açık internete bağlanan istemci.</param>
/// <param name="logger">Günlükleyici.</param>
public sealed class PublishedScoreChecker(HttpClient http, ILogger<PublishedScoreChecker> logger) : IPublishedScoreChecker
{
    private const int MaxPages = 6;
    private const int MaxParallel = 6;
    private const int MaxRedirects = 3;
    private const int MaxBytes = 2 * 1024 * 1024;

    public async Task<IReadOnlyList<AiScore>> VerifyAsync(MatchSummary match, IReadOnlyList<PublishedScoreClaim> claims, IReadOnlyList<string> searchPages,
        CancellationToken cancellationToken)
    {
        var scores = new List<AiScore>();
        if (claims.Count == 0)
            return scores;

        try
        {
            var written = claims.Select(c => c.Url).Distinct().Take(MaxPages).ToList();
            var pages = await ReadAsync(written, cancellationToken);
            // Önce her skor kendi yazılan adresinde, sonra diğer sayfalarda aranır.
            foreach (var claim in claims)
                Add(claim, pages.Where(p => p.Asked == claim.Url).Concat(pages));

            if (claims.Any(c => scores.All(s => s.Provider != c.Provider)))
            {
                var others = await ReadAsync(searchPages.Except(written).Distinct().Take(MaxPages).ToList(), cancellationToken);
                foreach (var claim in claims)
                    Add(claim, others);
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Published AI scores for fixture {FixtureId} could not be verified; the rest are not shown.", match.Id);
        }

        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("{Verified} of {Claimed} published AI scores verified for fixture {FixtureId}.", scores.Count, claims.Count, match.Id);

        return scores;

        void Add(PublishedScoreClaim claim, IEnumerable<NewsPage> pages)
        {
            if (scores.All(s => s.Provider != claim.Provider)
                && pages.Select(p => PublishedScores.Verify(p.Html, p.Address, match, claim)).FirstOrDefault(s => s is not null) is { } score)
                scores.Add(score);
        }
    }

    public async Task<IReadOnlyList<NewsPage>> ReadAsync(IReadOnlyList<string> urls, CancellationToken cancellationToken)
    {
        var pages = new List<NewsPage>();
        foreach (var group in urls.Chunk(MaxParallel))
            pages.AddRange((await Task.WhenAll(group.Select(u => ReadAsync(u, cancellationToken)))).OfType<NewsPage>());

        return pages;
    }

    private async Task<NewsPage?> ReadAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            var address = SourceLinkChecker.Checkable(url);
            for (var i = 0; i <= MaxRedirects && address is not null; i++)
            {
                using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    address = SourceLinkChecker.Checkable(new Uri(address, location).AbsoluteUri);

                    continue;
                }

                return response.IsSuccessStatusCode && response.Content.Headers.ContentType is { } type && IsPage(type.MediaType)
                    ? new NewsPage(url, address, await BodyAsync(response.Content, type, cancellationToken))
                    : null;
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogDebug(ex, "News page {Url} could not be read; its scores are not shown.", url);
        }

        return null;
    }

    private static bool IsPage(string? type) =>
        type is not null && (type.Equals("text/html", StringComparison.OrdinalIgnoreCase) || type.EndsWith("xml", StringComparison.OrdinalIgnoreCase));

    // HttpClient.Timeout başlıklardan sonrasını kapsamaz; gövdenin süresi ayrıca sınırlanır.
    private async Task<string> BodyAsync(HttpContent content, MediaTypeHeaderValue type, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(http.Timeout);
        await using var stream = await content.ReadAsStreamAsync(limit.Token);
        var buffer = new byte[MaxBytes];
        var length = await stream.ReadAtLeastAsync(buffer, MaxBytes, throwOnEndOfStream: false, limit.Token);
        // Eski Türkçe kodlamalarda da rakamlar ve model adları aynıdır; aksanlı harfi okunamayan takım eşleşmezse skor gösterilmez.
        var latin = type.CharSet?.Trim('"').StartsWith("iso-8859", StringComparison.OrdinalIgnoreCase) == true;

        return (latin ? Encoding.Latin1 : Encoding.UTF8).GetString(buffer, 0, length);
    }
}
