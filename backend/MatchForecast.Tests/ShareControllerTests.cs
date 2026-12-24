using MatchForecast.Api.Controllers;
using MatchForecast.Models.Response;

namespace MatchForecast.Tests;

// Paylaşım önizlemesi: maça özel Open Graph etiketleri, kaçışlı metin ve uygulamadaki maça yönlendirme; tahmin içeriği yok.
public class ShareControllerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(3));

    [Fact]
    public void Html_WritesMatchTitle_DayAndTime_AndRedirectsToTheMatch()
    {
        var match = new MatchSummary(1001, Now.AddHours(8), "Süper Lig", "Turkey", "Galatasaray", "Fenerbahçe", "NS");

        var html = ShareController.Html(match, 1001, "https://matchforecast.online", Now);

        Assert.Contains("<meta property=\"og:title\" content=\"Galatasaray – Fenerbahçe\">", html);
        Assert.Contains("<meta property=\"og:description\" content=\"Süper Lig · Bugün 20:00 · Yapay zeka destekli maç analizi\">", html);
        Assert.Contains("<meta property=\"og:image\" content=\"https://matchforecast.online/og-image.png\">", html);
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"0;url=/match/1001\">", html);
        Assert.Contains("<meta property=\"og:url\" content=\"https://matchforecast.online/match/1001\">", html);
    }

    // Önizleme botu aynı adrese geri yönlendirilmez.
    [Fact]
    public void Html_ForPreviewBots_HasNoRedirect()
    {
        var html = ShareController.Html(null, 5, "https://x.test", Now, redirect: false);

        Assert.DoesNotContain("http-equiv", html);
        Assert.Contains("<a href=\"/match/5\">", html);
    }

    [Fact]
    public void Html_EscapesNames_AndFallsBackWhenMatchIsUnknown()
    {
        var match = new MatchSummary(5, Now.AddDays(1), "Cup", "World", "A&B <FC>", "\"C\"", "NS");

        Assert.Contains("content=\"A&amp;B &lt;FC&gt; – &quot;C&quot;\"", ShareController.Html(match, 5, "https://x.test", Now));
        Assert.Contains("<meta property=\"og:title\" content=\"Maç Analiz\">", ShareController.Html(null, 5, "https://x.test", Now));
    }
}