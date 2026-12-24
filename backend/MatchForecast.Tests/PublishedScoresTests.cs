using System.Net;
using System.Text;
using System.Text.Json;
using MatchForecast.Api.Services.Absences;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatchForecast.Tests;

/// <summary>
/// Haberlerdeki yapay zeka skorlarının okunması ve sayfada doğrulanması (PublishedScores, PublishedScoreChecker).
/// </summary>
public class PublishedScoresTests
{
    private static readonly Uri Address = new("https://www.haber.example/spor/derbi");

    private static MatchSummary Match(string home = "Fenerbahçe", string away = "Trabzonspor") =>
        new(1, new DateTimeOffset(2026, 12, 13, 20, 0, 0, TimeSpan.FromHours(3)), "Süper Lig", "Turkey", home, away, "NS");

    private static string Page(string body, string title = "Yapay zeka tahmin etti: Fenerbahçe - Trabzonspor", string published = "2026-12-13") =>
        $"""
        <html><head><title>{title}</title><meta property="article:published_time" content="{published}T10:00:00+03:00">
        <meta property="og:site_name" content="Haber"><script>var x = "ChatGPT 9-0";</script></head><body>{body}</body></html>
        """;

    private static AiScore? Verify(string html, string provider, int home, int away, MatchSummary? match = null) =>
        PublishedScores.Verify(html, Address, match ?? Match(), new PublishedScoreClaim(provider, home, away, Address.AbsoluteUri));

    [Theory]
    [InlineData("<h2>CHATGPT: FENERBAHÇE 2-1 KAZANIR</h2>", "GPT", 2, 1, true)]
    [InlineData("<p>ChatGPT: 2-2 biter</p><p>Grok: Fenerbahçe 2-1 kazanır veya 1-1 biter</p>", "Grok", 2, 1, true)]
    [InlineData("<p>ChatGPT: 2-2 biter</p><p>Grok: Fenerbahçe 2-1 kazanır veya 1-1 biter</p>", "Grok", 1, 1, false)]
    [InlineData("<p>ChatGPT: berabere der</p><p>Grok: Fenerbahçe 2-1 kazanır</p>", "GPT", 2, 1, false)]
    [InlineData("<b>GEMİNİ'NİN TAHMİNİ:</b> Fenerbahçe 2 – 2 Trabzonspor", "Gemini", 2, 2, true)]
    [InlineData("Claude: Trabzonspor 2-1 kazanır", "Claude", 1, 2, true)]
    [InlineData("Claude: Trabzonspor 2-1 kazanır", "Claude", 2, 1, false)]
    [InlineData("Claude: Trabzonspor 1-2 Fenerbahçe", "Claude", 2, 1, true)]
    [InlineData("Claude, bordo-mavililerin 2-1 kazanacağını söylüyor. Claude: Fenerbahçe 1-2 Trabzonspor", "Claude", 1, 2, true)]
    [InlineData("Claude, bordo-mavililerin 2-1 kazanacağını söylüyor. Claude: Fenerbahçe 1-2 Trabzonspor", "Claude", 2, 1, false)]
    [InlineData("ChatGPT 4-2-3-1 dizilişini bekliyor", "GPT", 3, 1, false)]
    [InlineData("Skor yazmayan haber", "GPT", 9, 0, false)]
    public void FindsScore_NextToTheModelName(string body, string provider, int home, int away, bool found) =>
        Assert.Equal(found ? new AiScore(provider, home, away, "Haber", Address.AbsoluteUri) : null, Verify(Page(body), provider, home, away));

    [Theory]
    [InlineData("Yapay zeka tahmin etti: Fenerbahçe - Beşiktaş", "2026-12-13")]
    [InlineData("Yapay zeka tahmin etti: Fenerbahçe - Trabzonspor", "2026-05-02")]
    [InlineData("Yapay zeka tahmin etti: Fenerbahçe - Trabzonspor", "2026-12-14")]
    [InlineData("Yapay zeka tahmin etti: Fenerbahçe - Trabzonspor", "")]
    public void RejectsNewsOfAnotherMatch(string title, string published) =>
        Assert.Null(Verify(Page("ChatGPT: Fenerbahçe 2-1", title, published), AiScore.Gpt, 2, 1));

    [Fact]
    public void UsesHost_WhenSiteNameIsMissing() =>
        Assert.Equal("haber.example", Verify(Page("ChatGPT: 2-1").Replace("og:site_name", "x"), AiScore.Gpt, 2, 1)?.Source);

    [Fact]
    public void Claims_DropUnknownModelsAndInvalidRows()
    {
        using var json = JsonDocument.Parse("""
            [ { "model": "ChatGPT", "home": 2, "away": "1", "url": "https://a.example" }, { "model": "DeepSeek", "home": 1, "away": 1, "url": "https://a.example" },
              { "model": "Grok", "home": 12, "away": 1, "url": "https://a.example" }, { "model": "Claude", "home": 1, "away": 1 }, "bozuk" ]
            """);

        Assert.Equal([new PublishedScoreClaim(AiScore.Gpt, 2, 1, "https://a.example")], PublishedScores.Claims(json.RootElement));
        Assert.Empty(PublishedScores.Claims(null));
    }

    [Fact]
    public async Task Checker_FollowsRedirects_AndFallsBackToSearchPages()
    {
        var asked = new List<string>();
        var http = new HttpClient(new Pages(request =>
        {
            lock (asked)
                asked.Add(request.RequestUri!.AbsoluteUri);

            return request.RequestUri!.AbsoluteUri switch
            {
                "https://search.example/r1" => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = Address } },
                "https://search.example/r2" => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("http://127.0.0.1:8080/") } },
                "https://www.haber.example/spor/derbi" => Html(Page("ChatGPT: Fenerbahçe 2-1. Grok: 3-1")),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        }));
        var claims = new[]
        {
            new PublishedScoreClaim(AiScore.Gpt, 2, 1, "https://uydurma.example/yok"), new PublishedScoreClaim(AiScore.Grok, 0, 0, "file:///etc/passwd")
        };

        var scores = await new PublishedScoreChecker(http, NullLogger<PublishedScoreChecker>.Instance)
            .VerifyAsync(Match(), claims, ["https://search.example/r2", "https://search.example/r1"], CancellationToken.None);

        Assert.Equal([new AiScore(AiScore.Gpt, 2, 1, "Haber", Address.AbsoluteUri)], scores);
        Assert.DoesNotContain(asked, a => a.Contains("127.0.0.1") || a.StartsWith("file:"));
    }

    private static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") };

    private sealed class Pages(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
