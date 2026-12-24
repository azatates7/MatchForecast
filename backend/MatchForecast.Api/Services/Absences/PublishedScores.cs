using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

/// <summary>
/// Modelin bir haberde gördüğünü yazdığı skor; sayfada doğrulanmadan gösterilmez.
/// </summary>
/// <param name="Provider">AiScore sabitleri.</param>
/// <param name="Home">Ev sahibinin golü.</param>
/// <param name="Away">Deplasman takımının golü.</param>
/// <param name="Url">Haberin adresi.</param>
public sealed record PublishedScoreClaim(string Provider, int Home, int Away, string Url);

/*
 * Basının yayımladığı yapay zeka skorları (ChatGPT, Gemini, Claude, Grok): araştırma cevabından okuma ve haber sayfasında doğrulama. Saf mantık; sayfayı PublishedScoreChecker açar.
 * Bir skor ancak şu koşulların hepsi sağlanırsa kabul edilir:
 * - Haber bu maçındır: başlığında ya da özetinde iki takım da geçer ve en fazla MaxAgeDays gün önce, en geç maç günü yayımlanmıştır (eski derbilerin haberi elenir).
 * - Modelin adından sonra, başka bir modelin adı gelmeden yazan ilk skor budur.
 * - Skor kazanan takım başa alınarak yazılmışsa ("Galatasaray 2-1 kazanır", Galatasaray deplasmanda) çevrilerek karşılaştırılır.
 * Haber bir modele hem 1-2 hem 2-1 yazmışsa (biri kazanan başta) yanında takım adı olan okuma geçerlidir.
 */
/// <summary>
/// Haberlerdeki yapay zeka skorlarının okunması ve doğrulanması.
/// </summary>
public static partial class PublishedScores
{
    private const int MaxClaims = 8;
    private const int MaxGoals = 9;
    private const int MaxAgeDays = 7;
    private const int MaxSiteName = 30;
    // Skor modelin adından en fazla bu kadar karakter sonra aranır.
    private const int ScoreDistance = 300;
    // Skorun hangi takımla başladığını anlamak için bakılan metin.
    private const int TeamsBefore = 60;
    private const int TeamsAfter = 30;

    /// <summary>
    /// Araştırma isteğine eklenen bölüm; yalnızca haberi çıkan maçlarda (Süper Lig, Türkiye Kupası, Türk takımının Avrupa maçı) eklenir.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <returns>İstek metni.</returns>
    public static string Prompt(MatchSummary match) =>
        $$"""
        Yapay zeka skorları: basının bu maç için yayımladığı yapay zeka skor tahminlerini de ara (ör. "yapay zeka {{match.HomeTeam}} {{match.AwayTeam}} skor tahmini"). Cevaptaki JSON'a şu alanı ekle:
        "aiScores": [ { "model": "ChatGPT|Gemini|Claude|Grok", "home": 2, "away": 1, "url": "https://..." } ]
        home {{match.HomeTeam}} takımının, away {{match.AwayTeam}} takımının golüdür; haber kazananı başa yazmışsa çevir. Model birden çok skor verdiyse ilkini yaz.
        Yalnızca bu maçın haberinde açıkça yazan skoru ve o haberin tam adresini yaz; kendin tahmin etme. Bulamadıysan boş liste yaz.
        """;

    /// <summary>
    /// Model cevabındaki aiScores; tanınmayan model, geçersiz skor ve adressiz satır atılır.
    /// </summary>
    /// <param name="raw">Model cevabındaki aiScores.</param>
    /// <returns>Doğrulanacak skorlar; alan yoksa ya da bozuksa boş.</returns>
    public static IReadOnlyList<PublishedScoreClaim> Claims(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Array } list)
            return [];

        var claims = new List<PublishedScoreClaim>();
        foreach (var item in list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
        {
            var provider = Provider(Text(item, "model"));
            if (provider is not null && Goals(item, "home") is { } home && Goals(item, "away") is { } away && Text(item, "url") is { Length: > 0 } url)
                claims.Add(new PublishedScoreClaim(provider, home, away, url.Trim()));
        }

        return claims.Distinct().Take(MaxClaims).ToList();
    }

    /// <summary>
    /// Haber sayfasında skoru arar.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <param name="page">Sayfanın adresi (yönlendirmelerden sonra).</param>
    /// <param name="match">Maç.</param>
    /// <param name="claim">Aranan skor.</param>
    /// <returns>Kaynağıyla skor; sayfa bu maçın haberi değilse ya da skor yazmıyorsa null.</returns>
    public static AiScore? Verify(string html, Uri page, MatchSummary match, PublishedScoreClaim claim)
    {
        if (!IsArticleOf(html, match))
            return null;

        var readings = Readings(Plain(html), claim.Provider, match).ToList();
        var found = readings.Where(r => r.Home == claim.Home && r.Away == claim.Away).ToList();
        var mirrored = claim.Home != claim.Away && readings.Any(r => r.Home == claim.Away && r.Away == claim.Home);
        if (found.Count == 0 || (mirrored && !found.Any(r => r.Named)))
            return null;

        return new AiScore(claim.Provider, claim.Home, claim.Away, SiteName(html, page), page.AbsoluteUri);
    }

    private static bool IsArticleOf(string html, MatchSummary match)
    {
        var published = PublishedPattern().Match(html);
        if (!published.Success || !DateOnly.TryParseExact(published.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;

        var matchDay = DateOnly.FromDateTime(match.Kickoff.ToLocalTime().Date);
        if (date > matchDay || date < matchDay.AddDays(-MaxAgeDays))
            return false;

        var words = TeamMentions.Tokens(WebUtility.HtmlDecode(string.Join(' ', HeadlinePattern().Matches(html).Select(m => m.Value))));

        return Mentions(words, match.HomeTeam) && Mentions(words, match.AwayTeam);
    }

    // Modelin adının her geçişinden sonraki ilk skor, ev sahibi başta olacak biçimde.
    private static IEnumerable<(int Home, int Away, bool Named)> Readings(string text, string provider, MatchSummary match)
    {
        var models = ModelPattern().Matches(text);
        for (var i = 0; i < models.Count; i++)
        {
            if (Provider(models[i].Value) != provider)
                continue;

            var start = models[i].Index + models[i].Length;
            var next = models.Skip(i + 1).FirstOrDefault(m => Provider(m.Value) != provider)?.Index ?? text.Length;
            var segment = text[start..Math.Min(next, Math.Min(text.Length, start + ScoreDistance))];
            var score = ScorePattern().Match(segment);
            if (!score.Success)
                continue;

            int first = score.Groups[1].Value[0] - '0', second = score.Groups[2].Value[0] - '0';
            var before = TeamMentions.Tokens(segment[Math.Max(0, score.Index - TeamsBefore)..score.Index]);
            var end = score.Index + score.Length;
            var after = TeamMentions.Tokens(segment[end..Math.Min(segment.Length, end + TeamsAfter)]);
            bool homeBefore = Mentions(before, match.HomeTeam), awayBefore = Mentions(before, match.AwayTeam);
            // Skorun başındaki tek takım deplasmansa ilk sayı onundur; "Galatasaray 1-2 kaybeder" gibi belirsiz yazım çevrilmez.
            var awayFirst = awayBefore && !homeBefore && (first > second || Mentions(after, match.HomeTeam));

            yield return (awayFirst ? second : first, awayFirst ? first : second, homeBefore || awayBefore);
        }
    }

    private static bool Mentions(IReadOnlyList<string> words, string team) => TeamMentions.Score(words, team, "") >= 1;

    private static string? Provider(string? model)
    {
        var name = model?.ToLowerInvariant() ?? "";

        return name.Contains("gpt") ? AiScore.Gpt
            : name.Contains("gemini") ? AiScore.Gemini
            : name.Contains("claude") ? AiScore.Claude
            : name.Contains("grok") ? AiScore.Grok
            : null;
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Goals(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
            return null;

        var text = value.ValueKind is JsonValueKind.Number or JsonValueKind.String ? value.ToString() : "";

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var goals) && goals <= MaxGoals ? goals : null;
    }

    private static string SiteName(string html, Uri page)
    {
        var name = WebUtility.HtmlDecode(SiteNamePattern().Match(html).Groups["name"].Value).Trim();
        if (name.Length is > 0 and <= MaxSiteName)
            return name;

        return page.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? page.Host[4..] : page.Host;
    }

    // Etiketsiz, küçük harfli metin; "GEMİNİ" de bulunabilsin diye İ ve ı sadeleştirilir.
    private static string Plain(string html)
    {
        var text = WebUtility.HtmlDecode(TagPattern().Replace(HiddenPattern().Replace(html, " "), " "));
        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
            clean.Append(c is 'İ' or 'ı' ? 'i' : char.ToLowerInvariant(c));

        return SpacePattern().Replace(clean.ToString(), " ");
    }

    [GeneratedRegex("""(?:published_time|datePublished)["'\s:=]{1,6}(?:content\s*=\s*["'])?(?<date>\d{4}-\d{2}-\d{2})""", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex PublishedPattern();

    [GeneratedRegex("""<title[^>]*>[^<]*|<meta\b[^>]*\b(?:og:title|description)\b[^>]*>""", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex HeadlinePattern();

    [GeneratedRegex("""og:site_name["']\s+content\s*=\s*["'](?<name>[^"'<>]*)""", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex SiteNamePattern();

    [GeneratedRegex(@"<(script|style|noscript)\b.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex HiddenPattern();

    [GeneratedRegex("<[^>]*>", RegexOptions.None, 1000)]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"\s+", RegexOptions.None, 1000)]
    private static partial Regex SpacePattern();

    // Skorları karışmasın diye gösterilmeyen modellerin adı da tanınır.
    [GeneratedRegex(@"\b(?:chatgpt|gpt|gemini|claude|grok|deepseek|copilot|perplexity|kumru|cloud|meta ai|mistral)", RegexOptions.None, 1000)]
    private static partial Regex ModelPattern();

    // Diziliş (4-2-3-1), tarih ve iki basamaklı sayılar skor sayılmaz.
    [GeneratedRegex(@"(?<![\d.,-])(\d)\s?[-–—]\s?(\d)(?![\d-]|[.,]\d|\s?[-–—]\s?\d)", RegexOptions.None, 1000)]
    private static partial Regex ScorePattern();
}
