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

/// <summary>
/// Açılmış bir haberin skor aranan kısmı.
/// </summary>
/// <param name="Link">Haberin listedeki adresi; aynı haber yeniden açılmaz.</param>
/// <param name="Url">Yönlendirmelerden sonraki adres.</param>
/// <param name="Site">Haber sitesinin adı.</param>
/// <param name="Published">Yayın günü ("2026-12-24").</param>
/// <param name="Headline">Başlığın ve özetin sözcükleri.</param>
/// <param name="Text">Model adları ve onları izleyen metin; model adı geçmiyorsa boş.</param>
public sealed record ScoreArticle(string Link, string Url, string Site, string Published, string Headline, string Text);

/*
 * Basının yayımladığı yapay zeka skorları (ChatGPT, Gemini, Claude, Grok, Kumru): araştırma cevabından okuma ve haber sayfasında doğrulama. Saf mantık; sayfayı PublishedScoreChecker açar.
 * Bir skor ancak şu koşulların hepsi sağlanırsa kabul edilir:
 * - Haber bu maçındır: başlığında ya da özetinde iki takım da geçer ve en fazla MaxAgeDays gün önce, en geç maç günü yayımlanmıştır (eski derbilerin haberi elenir).
 * - Modelin adından sonra, başka bir modelin adı gelmeden yazan ilk skor budur.
 * - Skor kazanan takım başa alınarak yazılmışsa ("Galatasaray 2-1 kazanır", Galatasaray deplasmanda) çevrilerek karşılaştırılır.
 * Haber bir modele hem 1-2 hem 2-1 yazmışsa (biri kazanan başta) yanında takım adı olan okuma geçerlidir.
 * Scores ise araştırma olmadan, skoru doğrudan haberden alır (ScoreNews). Karşılaştıracak ikinci kaynak olmadığı için hangi takımın golü olduğu belli olmayan yazım atlanır (IsClear).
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
    // Geçmiş maçın ya da ilk yarının skorunu anlamak için bakılan metin.
    private const int ContextBefore = 40;
    // Skorun hemen önündeki takım.
    private const int TeamNear = 25;

    private static readonly string[] Providers = [AiScore.Gpt, AiScore.Gemini, AiScore.Claude, AiScore.Grok, AiScore.Kumru];

    /// <summary>
    /// Araştırma isteğine eklenen bölüm; yalnızca haberi çıkan maçlarda (Süper Lig, Türkiye Kupası, Türk takımının Avrupa maçı) eklenir.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <returns>İstek metni.</returns>
    public static string Prompt(MatchSummary match) =>
        $$"""
        Yapay zeka skorları: basının bu maç için yayımladığı yapay zeka skor tahminlerini de ara (ör. "yapay zeka {{match.HomeTeam}} {{match.AwayTeam}} skor tahmini"). Cevaptaki JSON'a şu alanı ekle:
        "aiScores": [ { "model": "ChatGPT|Gemini|Claude|Grok|Kumru", "home": 2, "away": 1, "url": "https://..." } ]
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
        if (Article(html, page) is not { } article || !IsArticleOf(article, match))
            return null;

        var readings = Readings(article.Text, claim.Provider, match).ToList();
        var found = readings.Where(r => r.Home == claim.Home && r.Away == claim.Away).ToList();
        var mirrored = claim.Home != claim.Away && readings.Any(r => r.Home == claim.Away && r.Away == claim.Home);
        if (found.Count == 0 || (mirrored && !found.Any(r => r.Named)))
            return null;

        return new AiScore(claim.Provider, claim.Home, claim.Away, article.Site, article.Url);
    }

    /// <summary>
    /// Haberin yazdığı bütün skorlar; araştırma cevabı gerekmez.
    /// </summary>
    /// <param name="article">Haber.</param>
    /// <param name="match">Maç.</param>
    /// <returns>Model başına en çok bir skor; haber bu maçın değilse boş.</returns>
    public static IReadOnlyList<AiScore> Scores(ScoreArticle article, MatchSummary match)
    {
        if (article.Text.Length == 0 || !IsArticleOf(article, match))
            return [];

        var scores = new List<AiScore>();
        foreach (var provider in Providers)
        {
            var clear = Readings(article.Text, provider, match).Where(r => r.Clear).ToList();
            var named = clear.Where(r => r.Named).Take(1).ToList();
            var others = clear.Select(r => (r.Home, r.Away)).Distinct().ToList();
            // Takım adı yazmayan skorlar birbirini tutmuyorsa hangisinin tahmin olduğu bilinemez.
            if (named.Count > 0)
                scores.Add(new AiScore(provider, named[0].Home, named[0].Away, article.Site, article.Url));
            else if (others.Count == 1)
                scores.Add(new AiScore(provider, others[0].Home, others[0].Away, article.Site, article.Url));
        }

        return scores;
    }

    /// <summary>
    /// Sayfanın skor aranan kısmını ayırır.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <param name="page">Sayfanın adresi (yönlendirmelerden sonra).</param>
    /// <param name="link">Haberin listedeki adresi; verilmezse sayfanın adresi.</param>
    /// <returns>Haber; yayın günü yazmıyorsa null.</returns>
    public static ScoreArticle? Article(string html, Uri page, string? link = null)
    {
        var published = PublishedPattern().Match(html);
        if (!published.Success)
            return null;

        var headline = TeamMentions.Tokens(WebUtility.HtmlDecode(string.Join(' ', HeadlinePattern().Matches(html).Select(m => m.Value))));
        var text = Plain(html);
        // Bazı haberler Claude'u "Cloud" diye yazar; başka bir şeyle karışmasın diye haberde Claude da geçmelidir.
        if (text.Contains("claude") || headline.Any(w => w.StartsWith("claude", StringComparison.Ordinal)))
            text = CloudPattern().Replace(text, "claude");

        return new ScoreArticle(link ?? page.AbsoluteUri, page.AbsoluteUri, SiteName(html, page), published.Groups["date"].Value, string.Join(' ', headline.Distinct()), ModelText(text));
    }

    /// <summary>
    /// Haber bu maçın mı: başlığında ya da özetinde iki takım da geçer ve maçtan en çok MaxAgeDays gün önce yayımlanmıştır.
    /// </summary>
    /// <param name="article">Haber.</param>
    /// <param name="match">Maç.</param>
    /// <returns>Bu maçın haberiyse true.</returns>
    public static bool IsArticleOf(ScoreArticle article, MatchSummary match)
    {
        if (!DateOnly.TryParseExact(article.Published, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return false;

        var matchDay = DateOnly.FromDateTime(match.Kickoff.ToLocalTime().Date);
        if (date > matchDay || date < matchDay.AddDays(-MaxAgeDays))
            return false;

        var words = article.Headline.Split(' ');

        return Mentions(words, match.HomeTeam) && Mentions(words, match.AwayTeam);
    }

    // Yalnızca model adlarının ardından skor aranan parçalar; üst üste binenler birleşir.
    private static string ModelText(string text)
    {
        var parts = new StringBuilder();
        var end = 0;
        foreach (Match model in ModelPattern().Matches(text))
        {
            var start = Math.Max(end, model.Index);
            if (model.Index > end && parts.Length > 0)
                parts.Append(' ');

            var stop = Math.Min(text.Length, model.Index + model.Length + ScoreDistance);
            parts.Append(text, start, stop - start);
            end = stop;
        }

        return parts.ToString();
    }

    /// <summary>
    /// Haberde bir modelin adından sonra yazan skor, ev sahibi başta.
    /// </summary>
    /// <param name="Home">Ev sahibinin golü.</param>
    /// <param name="Away">Deplasman takımının golü.</param>
    /// <param name="Named">Skorun önünde takım adı var.</param>
    /// <param name="Clear">Hangi sayının hangi takıma ait olduğu belli.</param>
    private readonly record struct Reading(int Home, int Away, bool Named, bool Clear);

    // Modelin adının her geçişinden sonraki ilk skor; geçmiş maçın ve ilk yarının skoru atlanır.
    private static IEnumerable<Reading> Readings(string text, string provider, MatchSummary match)
    {
        var models = ModelPattern().Matches(text);
        for (var i = 0; i < models.Count; i++)
        {
            if (Provider(models[i].Value) != provider)
                continue;

            var start = models[i].Index + models[i].Length;
            var next = models.Skip(i + 1).FirstOrDefault(m => Provider(m.Value) != provider)?.Index ?? text.Length;
            var segment = text[start..Math.Min(next, Math.Min(text.Length, start + ScoreDistance))];
            var previous = 0;
            foreach (Match score in ScorePattern().Matches(segment))
            {
                var context = segment[Math.Max(previous, score.Index - ContextBefore)..score.Index];
                previous = score.Index + score.Length;
                if (OtherScorePattern().IsMatch(context))
                    continue;

                yield return ReadingOf(segment, score, match);

                break;
            }
        }
    }

    private static Reading ReadingOf(string segment, Match score, MatchSummary match)
    {
        int first = score.Groups[1].Value[0] - '0', second = score.Groups[2].Value[0] - '0';
        var beforeText = segment[Math.Max(0, score.Index - TeamsBefore)..score.Index];
        var end = score.Index + score.Length;
        var afterText = segment[end..Math.Min(segment.Length, end + TeamsAfter)];
        IReadOnlyList<string> before = TeamMentions.Tokens(beforeText), after = TeamMentions.Tokens(afterText);
        bool homeBefore = Mentions(before, match.HomeTeam), awayBefore = Mentions(before, match.AwayTeam);
        bool homeAfter = Mentions(after, match.HomeTeam), awayAfter = Mentions(after, match.AwayTeam);
        // Skorun başındaki tek takım deplasmansa ilk sayı onundur; "Galatasaray 1-2 kaybeder" gibi belirsiz yazım çevrilmez.
        var awayFirst = awayBefore && !homeBefore && (first > second || homeAfter);

        return new Reading(awayFirst ? second : first, awayFirst ? first : second, homeBefore || awayBefore, IsClear());

        bool IsClear()
        {
            if (first == second)
                return true;

            var near = TeamMentions.Tokens(beforeText[Math.Max(0, beforeText.Length - TeamNear)..]);
            bool homeNear = Mentions(near, match.HomeTeam), awayNear = Mentions(near, match.AwayTeam);
            // "Fenerbahçe 2-1 Trabzonspor": iki yanında iki takım.
            if (homeNear && !awayNear && awayAfter && !homeAfter)
                return true;

            if (awayNear && !homeNear && homeAfter && !awayAfter)
                return awayFirst;

            // "Trabzonspor karşısında 2-1", "Fenerbahçe 2-1 kaybeder": ilk sayının kimin olduğu belli değil.
            if (DoubtPattern().IsMatch(beforeText) || DoubtPattern().IsMatch(afterText))
                return false;

            // "Skor tahmini: 1-2" ve "ChatGPT 1-2" ev sahibi başta yazılır; "sarı-lacivertliler 2-1 kazanır" yazılmayabilir.
            var label = segment[..score.Index].TrimEnd(' ', '-', '–', '"', '“') is var lead && (lead.Length == 0 || lead[^1] == ':');
            var wins = WinPattern().IsMatch(afterText);
            if (homeBefore == awayBefore)
                return (homeBefore || label) && !wins;

            return homeBefore ? first > second || !wins : awayFirst || label;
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
            : name.Contains("kumru") ? AiScore.Kumru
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

    [GeneratedRegex(@"\bcloud\b", RegexOptions.None, 1000)]
    private static partial Regex CloudPattern();

    // Tahmin olmayan skorlar: ilk yarı ve oynanmış maçlar.
    [GeneratedRegex("ilk yari|ilk devre|ilk maç|son maç|geçen|alinan|oynanan|yendiği", RegexOptions.None, 1000)]
    private static partial Regex OtherScorePattern();

    [GeneratedRegex("karşisinda|önünde|deplasman|kaybe|mağlup|yenil", RegexOptions.None, 1000)]
    private static partial Regex DoubtPattern();

    [GeneratedRegex("kazan|galip|galibiyet|yener|üstün", RegexOptions.None, 1000)]
    private static partial Regex WinPattern();

    // Diziliş (4-2-3-1), tarih ve iki basamaklı sayılar skor sayılmaz.
    [GeneratedRegex(@"(?<![\d.,-])(\d)\s?[-–—]\s?(\d)(?![\d-]|[.,]\d|\s?[-–—]\s?\d)", RegexOptions.None, 1000)]
    private static partial Regex ScorePattern();
}
