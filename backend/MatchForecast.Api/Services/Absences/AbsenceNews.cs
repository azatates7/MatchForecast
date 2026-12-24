using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

/// <summary>
/// Haber listesindeki bir maç haberi.
/// </summary>
/// <param name="Url">Adresi.</param>
/// <param name="Words">Adresinin ve başlığının aksansız sözcükleri.</param>
public sealed record MatchNewsLink(string Url, string Words);

/// <summary>
/// Maç önü haberlerinde yazan eksikler.
/// </summary>
/// <param name="Players">Kadrodaki oyuncuyla eşleşen eksikler.</param>
/// <param name="Sources">Eksiklerin yazdığı haberler.</param>
public sealed record AbsenceNewsReport(IReadOnlyList<TeamAbsence> Players, IReadOnlyList<AbsenceSource> Sources)
{
    public static readonly AbsenceNewsReport Empty = new([], []);
}

/*
 * Türk basınının maç önü haberlerindeki eksikler; Google araması ve AI çağrısı yoktur. Araştırmanın kaçırdığı, haftalar önce açıklanmış ama süren sakatlıkları yakalar.
 * - Sitelerin haber listeleri (ScoreNews:Pages) en sık LinksTtl'de bir okunur; başlığında ya da adresinde iki takım da geçen en çok MaxArticles haber açılır. Kayıtlar V2 ile ortaktır (AbsenceNews.java).
 * - Yalnızca iki yazım okunur: "... forma giyemeyecek / uzak kalacak" gibi kesin cümle ve "Sakatlar: ..." listesi. "Dönüyor", "bekleniyor", "yetişebilir" gibi sözler ya da başka bir maç geçen cümle atlanır.
 * - Ad, iki takımın kadrosunda tek bir oyuncuya uymalıdır: soyadı aynı, önünde ad yazıyorsa baş harfi de aynı. Uymayan ad eklenmez.
 * - Fail-open: haber okunamazsa eksikler diğer kaynaklardan gelir.
 */
/// <summary>
/// Maç önü haberlerinden eksik oyuncuları okur.
/// </summary>
/// <param name="pages">Yalnızca açık internete bağlanan sayfa okuyucu.</param>
/// <param name="cache">Haber listesi ve maçın haberleri.</param>
/// <param name="configuration">Site adresleri.</param>
/// <param name="logger">Günlükleyici.</param>
public sealed partial class AbsenceNews(IPublishedScoreChecker pages, IRedisCacheService cache, IConfiguration configuration, ILogger<AbsenceNews> logger)
{
    private const int MaxArticles = 6;
    private const int MaxLinks = 800;
    private const int MaxLines = 40;
    private const int MaxLine = 600;
    private const int MaxSources = 2;
    private const int MaxListLength = 300;
    // Önünde ad yazmayan soyadı en az bu uzunluktaysa eşleşir ("Ay", "Can" gibi sözcükler karışmasın).
    private const int MinBareName = 4;
    private const int MinSurname = 3;
    private const int MaxFirstNames = 3;
    private static readonly TimeSpan LinksTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ArticlesTtl = TimeSpan.FromHours(1);
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Maçın haberlerinde yazan eksikler; hiçbir zaman exception fırlatmaz.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="squads">Takım adı =&gt; kadro.</param>
    /// <param name="cancellationToken">İptal tokenı.</param>
    /// <returns>Eksikler ve kaynakları.</returns>
    public async Task<AbsenceNewsReport> FindAsync(MatchSummary match, IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> squads, CancellationToken cancellationToken)
    {
        try
        {
            if (squads.Count == 0)
                return AbsenceNewsReport.Empty;

            var articles = await cache.GetAsync<List<ScoreArticle>>(CacheKeys.AbsenceNews(match.Id));
            if (articles is null)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(MaxWait);
                articles = await ReadAsync(match, timeout.Token);
            }

            return Report(articles, match, squads);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Absence news for fixture {FixtureId} could not be read; using the other sources.", match.Id);

            return AbsenceNewsReport.Empty;
        }
    }

    private async Task<List<ScoreArticle>> ReadAsync(MatchSummary match, CancellationToken cancellationToken)
    {
        var addresses = (configuration["ScoreNews:Pages"] ?? ScoreNews.DefaultPages)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => !a.Contains("yapay-zeka", StringComparison.Ordinal)).ToList();
        if (addresses.Count == 0)
            return [];

        var links = await cache.GetAsync<List<MatchNewsLink>>(CacheKeys.MatchNews);
        if (links is null)
        {
            var lists = await pages.ReadAsync(addresses, cancellationToken);
            links = lists.SelectMany(l => ScoreNews.Entries(l.Html, l.Address)).Where(l => PreviewPattern().IsMatch(l.Words)).DistinctBy(l => l.Url).Take(MaxLinks).ToList();
            if (links.Count > 0)
                await cache.SetAsync(CacheKeys.MatchNews, links, LinksTtl);
        }

        var opened = links.Where(l => IsAbout(l.Words, match)).OrderByDescending(l => SquadNewsPattern().IsMatch(l.Words)).Select(l => l.Url).Take(MaxArticles).ToList();
        var articles = (await pages.ReadAsync(opened, cancellationToken))
            .Select(p => PublishedScores.Article(p.Html, p.Address, p.Asked) is { } a ? a with { Text = Text(p.Html) } : null)
            .OfType<ScoreArticle>()
            .Where(a => a.Text.Length > 0 && IsAbout(a.Headline, match) && PublishedScores.IsArticleOf(a, match))
            .ToList();
        // Haber listeleri okunamadıysa boş sonuç saklanmaz.
        if (links.Count > 0)
            await cache.SetAsync(CacheKeys.AbsenceNews(match.Id), articles, articles.Count > 0 ? ArticlesTtl : LinksTtl);

        logger.LogInformation("Absence news for fixture {FixtureId}: {Opened} articles opened, {Used} with absences.", match.Id, opened.Count, articles.Count);

        return articles;
    }

    // Altyapı, kadın takımı ve diğer branşların haberleri A takımının maçı değildir.
    private static bool IsAbout(string words, MatchSummary match)
    {
        var tokens = words.Split(' ');

        return !OtherTeamPattern().IsMatch(words) && TeamMentions.Score(tokens, match.HomeTeam, "") >= 1 && TeamMentions.Score(tokens, match.AwayTeam, "") >= 1;
    }

    /// <summary>
    /// Haberlerdeki eksikleri kadrolarla eşleştirir.
    /// </summary>
    /// <param name="articles">Maçın haberleri (Text: eksik yazan satırlar).</param>
    /// <param name="match">Maç.</param>
    /// <param name="squads">Takım adı =&gt; kadro.</param>
    /// <returns>Eksikler ve kaynakları; bir haber kesin, diğeri şüpheli yazdıysa kesin olan geçerlidir.</returns>
    public static AbsenceNewsReport Report(IReadOnlyList<ScoreArticle> articles, MatchSummary match, IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> squads)
    {
        var players = new List<TeamAbsence>();
        var sources = new List<AbsenceSource>();
        foreach (var article in articles)
        {
            var found = article.Text.Split('\n').SelectMany(line => Absences(line, match, squads)).ToList();
            foreach (var absence in found)
            {
                var index = players.FindIndex(p => p.PlayerId == absence.PlayerId);
                if (index < 0)
                    players.Add(absence);
                else if (players[index].Status == TeamAbsence.Doubtful && absence.Status != TeamAbsence.Doubtful)
                    players[index] = absence;
            }

            if (found.Count > 0 && sources.Count < MaxSources)
                sources.Add(new AbsenceSource(article.Site, article.Url));
        }

        return new AbsenceNewsReport(players, sources);
    }

    /// <summary>
    /// Haberin eksik yazan satırları.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <returns>Satır sonuyla ayrılmış cümleler ve listeler; yoksa boş metin.</returns>
    public static string Text(string html)
    {
        var text = BlockPattern().Replace(HiddenPattern().Replace(html, " "), "\n");
        text = WebUtility.HtmlDecode(TagPattern().Replace(text, " ")).Normalize(NormalizationForm.FormC);
        var blocks = text.Split('\n').Select(b => SpacePattern().Replace(b, " ").Trim()).Where(b => b.Length > 0).ToList();
        var lines = new List<string>();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (ListPattern().IsMatch(Fold(blocks[i])))
                // Adlar başlığın altındaki satırda da olabilir.
                lines.Add(blocks[i].EndsWith(':') && i + 1 < blocks.Count ? $"{blocks[i]} {blocks[i + 1]}" : blocks[i]);
            else
                lines.AddRange(SentencePattern().Split(blocks[i]).Where(s => OutPattern().IsMatch(Fold(s))));
        }

        return string.Join('\n', lines.Where(l => l.Length <= MaxLine).Distinct().Take(MaxLines));
    }

    private static IEnumerable<TeamAbsence> Absences(string line, MatchSummary match, IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> squads)
    {
        var folded = Fold(line);
        var lists = ListPattern().Matches(folded);

        return lists.Count > 0 ? lists.SelectMany(l => Listed(line, folded, l, match, squads)) : Stated(line, folded, match, squads);
    }

    // "Sakatlar: Agbadou, Trossard, Taylan Bulut (Şüpheli)".
    private static IEnumerable<TeamAbsence> Listed(string line, string folded, Match label, MatchSummary match, IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> squads)
    {
        var start = label.Index + label.Length;
        var next = LabelPattern().Match(folded, start);
        var end = Math.Min(next.Success ? next.Index : line.Length, start + MaxListLength);
        foreach (var name in Names(line, folded, start, end, match, squads, ""))
        {
            var stop = folded.IndexOf(',', name.End, end - name.End);
            var note = folded[name.End..(stop < 0 ? end : stop)];
            var (status, reason) = DoubtPattern().IsMatch(note) || label.Value.Contains("supheli") ? Doubtful
                : Kind(note.Contains('(') && KindPattern().IsMatch(note) ? note : label.Value);

            yield return Absence(name, status, reason);
        }
    }

    // "Sakatlıkları süren Trossard ve Agbadou, Eskişehirspor maçında forma giyemeyecek."
    private static IEnumerable<TeamAbsence> Stated(string line, string folded, MatchSummary match, IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> squads)
    {
        var start = 0;
        foreach (Match verb in OutPattern().Matches(folded))
        {
            // Karşıt cümleciğin oyuncuları eksik değildir ("Rashica ilk 11'de başlarken Trossard ...").
            var from = ContrastPattern().Matches(folded[start..verb.Index]).LastOrDefault() is { } contrast ? start + contrast.Index + contrast.Length : start;
            start = verb.Index + verb.Length;
            var clause = folded[from..verb.Index];
            if (VetoPattern().IsMatch(clause) || IsOtherMatch(line[from..verb.Index], match))
                continue;

            var kinds = KindPattern().Matches(clause);
            foreach (var name in Names(line, folded, from, verb.Index, match, squads, verb.Value))
            {
                // Oyuncunun gerekçesi önünde yazar; yazmıyorsa arkasındaki.
                var kind = kinds.LastOrDefault(k => from + k.Index < name.Start) ?? kinds.FirstOrDefault();
                var (status, reason) = Kind(kind?.Value ?? "");

                yield return Absence(name, status, reason);
            }
        }
    }

    // "Göztepe maçında oynamayacak": bu maçın takımı ya da turnuvası değilse cümle başka maç içindir.
    private static bool IsOtherMatch(string clause, MatchSummary match) =>
        OtherMatchPattern().Matches(clause).Any(m =>
        {
            var words = TeamMentions.Tokens(m.Groups["name"].Value);

            return TeamMentions.Score(words, match.HomeTeam, match.AwayTeam) < 1 && !words.Any(w => w.StartsWith("kupa", StringComparison.Ordinal) || w.StartsWith("lig", StringComparison.Ordinal));
        });

    private static TeamAbsence Absence(FoundName name, string status, LocalizedText reason) =>
        new(name.Team, name.Player.Name, status, reason, name.Player.Id, name.Player.Position, name.Player.Number, name.Player.Photo);

    private static readonly (string Status, LocalizedText Reason) Doubtful = (TeamAbsence.Doubtful, LocalizedText.Of("Şüpheli", "Doubtful"));

    private static (string Status, LocalizedText Reason) Kind(string text)
    {
        bool injured = InjuredPattern().IsMatch(text), suspended = SuspendedPattern().IsMatch(text);

        return injured && suspended ? (TeamAbsence.NotInSquad, LocalizedText.Of("Sakat ya da cezalı", "Injured or suspended"))
            : injured ? (TeamAbsence.Injured, LocalizedText.Of("Sakatlık", "Injury"))
            : suspended ? (TeamAbsence.Suspended, LocalizedText.Of("Cezalı", "Suspended"))
            : IllPattern().IsMatch(text) ? (TeamAbsence.Injured, LocalizedText.Of("Sağlık sorunu", "Illness"))
            : (TeamAbsence.NotInSquad, LocalizedText.Of("Bu maçta oynamayacak", "Will not play in this match"));
    }

    /// <summary>
    /// Metinde geçen kadro oyuncusu.
    /// </summary>
    /// <param name="Team">Takımı.</param>
    /// <param name="Player">Oyuncu.</param>
    /// <param name="Start">Soyadının metindeki yeri.</param>
    /// <param name="End">Soyadının bittiği yer.</param>
    private readonly record struct FoundName(string Team, SquadPlayer Player, int Start, int End);

    private static IEnumerable<FoundName> Names(string line, string folded, int from, int to, MatchSummary match,
        IReadOnlyDictionary<string, IReadOnlyList<SquadPlayer>> squads, string verb)
    {
        var words = WordPattern().Matches(line).Where(w => w.Index >= from && w.Index + w.Length <= to).ToList();
        for (var i = 0; i < words.Count; i++)
        {
            var end = words[i].Index + words[i].Length;
            if (!char.IsUpper(words[i].Value[0]) || !IsSubject(folded[end..to], verb) || IsFirstName(i))
                continue;

            var word = folded[words[i].Index..end];
            var firstNames = FirstNames(i).ToList();
            var candidates = squads.SelectMany(s => s.Value.Select(p => (Team: s.Key, Player: p, Parts: TeamMentions.Tokens(p.Name))))
                .Where(c => c.Parts.Count > 0 && c.Parts[^1] == word && Fits(c.Parts, word, firstNames)).ToList();
            if (candidates.Count == 1)
                yield return new FoundName(candidates[0].Team, candidates[0].Player, words[i].Index, end);
        }

        // Hemen ardından büyük harfli başka bir ad geliyorsa sözcük soyadı değildir; takım adı olabilir ("Trossard Eskişehirspor karşısında").
        bool IsFirstName(int i) =>
            i + 1 < words.Count && char.IsUpper(words[i + 1].Value[0]) && line[(words[i].Index + words[i].Length)..words[i + 1].Index] is " " or "-"
            && TeamMentions.Score([Fold(words[i + 1].Value)], match.HomeTeam, match.AwayTeam) < 1;

        // Soyadının önündeki bitişik adlar; "Belçikalı", "Kaptan" gibi sıfatlar ad değildir.
        IEnumerable<string> FirstNames(int i)
        {
            for (var j = i - 1; j >= 0 && j >= i - MaxFirstNames; j--)
            {
                var gap = line[(words[j].Index + words[j].Length)..words[j + 1].Index];
                var name = Fold(words[j].Value);
                if (gap is not (" " or "-" or "." or ". ") || !char.IsUpper(words[j].Value[0]) || TitlePattern().IsMatch(name))
                    yield break;

                yield return name;
            }
        }
    }

    private static bool Fits(IReadOnlyList<string> parts, string word, IReadOnlyList<string> firstNames)
    {
        // Kadroda tek adla yazılan oyuncu ("Talisca").
        if (parts.Count == 1)
            return word.Length >= MinBareName;

        return firstNames.Count == 0
            ? word.Length >= MinBareName
            : word.Length >= MinSurname && firstNames.Any(f => parts.Take(parts.Count - 1).Any(p => p[0] == f[0]));
    }

    // Kesme işaretli ek, oyuncunun cümlenin öznesi olmadığını gösterir ("Trossard'ın yerine"); "X'ten yararlanamayacak" ve "X'in yanı sıra" dışında.
    private static bool IsSubject(string rest, string verb)
    {
        var suffix = SuffixPattern().Match(rest);

        return !suffix.Success || suffix.Groups["also"].Success || (verb.StartsWith("yararlan", StringComparison.Ordinal) && suffix.Groups["from"].Success);
    }

    // Aksansız, küçük harfli metin; harflerin yeri değişmez.
    private static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text)
            folded.Append(c is 'İ' or 'ı' ? 'i' : char.IsLetter(c) ? char.ToLowerInvariant(c.ToString().Normalize(NormalizationForm.FormD)[0]) : c is '’' or '‘' or '`' ? '\'' : c);

        return folded.ToString();
    }

    [GeneratedRegex(@"<(script|style|noscript)\b.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex HiddenPattern();

    [GeneratedRegex(@"[\r\n]*<(?:br|/?(?:p|div|li|ul|ol|h\d|td|tr|table|section|article|title))\b[^>]*>", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex BlockPattern();

    [GeneratedRegex("<[^>]*>", RegexOptions.None, 1000)]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"[\s\u00A0]+", RegexOptions.None, 1000)]
    private static partial Regex SpacePattern();

    // "L. Trossard" ve "18. hafta" cümle sonu değildir.
    [GeneratedRegex(@"(?<=[^\s.\d][^\s.\d][.!?…])\s+", RegexOptions.None, 1000)]
    private static partial Regex SentencePattern();

    [GeneratedRegex(@"\p{L}+", RegexOptions.None, 1000)]
    private static partial Regex WordPattern();

    // Buradan sonrakiler Fold edilmiş metinde aranır.
    [GeneratedRegex(@"\b(?:mac|muhtemel|sakat|eksik|cezali|kadro|konuk|agirl|karsil|kanal|hazir|deplasman|kupa)", RegexOptions.None, 1000)]
    private static partial Regex PreviewPattern();

    [GeneratedRegex(@"\b(?:muhtemel|sakat|eksik|cezali|kadro)", RegexOptions.None, 1000)]
    private static partial Regex SquadNewsPattern();

    [GeneratedRegex(@"\bu ?1\d\b|\b(?:kadin|basket|voleybol|hentbol|akademi)", RegexOptions.None, 1000)]
    private static partial Regex OtherTeamPattern();

    // Kesin ve bu maça ait yüklem; ardından isim gelen sıfat-fiil ("forma giyemeyecek Trossard'ın yerine") sayılmaz.
    [GeneratedRegex(@"\b(?:uzak kal(?:acak|iyor)|forma giy(?:eme|me)(?:yecek)|forma giyemiyor|(?:gorev|yer(?:ini|lerini)?) (?:al|yap)a?m(?:ayacak|iyor)|oyna(?:ya)?mayacak|oynayamiyor|yararlanam(?:ayacak|iyor)|sahada ola?mayacak|kadroda (?:yok|bulunmuyor|olmayacak))(?:lar|ler)?(?=\s*(?:$|[.,;:!?)""”…]))", RegexOptions.None, 1000)]
    private static partial Regex OutPattern();

    [GeneratedRegex(@"\b(?:(?:sakat|cezali|eksik|supheli)(?:lar|ler)?(?: ve | veya | ya da |, ?|/| - ))?(?:sakat|cezali|eksik|supheli)(?:lar|ler)?(?: (?:oyuncular|futbolcular|isimler))?\s*:", RegexOptions.None, 1000)]
    private static partial Regex ListPattern();

    [GeneratedRegex(@"[a-z0-9']+(?: [a-z0-9']+)?\s*:", RegexOptions.None, 1000)]
    private static partial Regex LabelPattern();

    [GeneratedRegex(@"\b\w+(?:rken|iken)\b|\b(?:ancak|ama|fakat|ise)\b|;", RegexOptions.None, 1000)]
    private static partial Regex ContrastPattern();

    [GeneratedRegex(@"atlat|iyiles|\bdon(?:en|du|uyor|mesi|ecek|us)|yebil|abil|netles|belirsiz|beklen|ihtimal|haric|disinda|degil|\bgecen (?:hafta|mac|sezon)|gectigimiz|onceki|yerine\b|yoklug|iddia|olursa|gorurse|sinirinda", RegexOptions.None, 1000)]
    private static partial Regex VetoPattern();

    [GeneratedRegex(@"supheli|belirsiz|soru isareti|son karar", RegexOptions.None, 1000)]
    private static partial Regex DoubtPattern();

    [GeneratedRegex(@"\b(?:sakat|ameliyat|kirik|kirig|cezali|cezasi|kirmizi kart|sari kart|hasta(?!ne)|rahatsiz|iltihap|iltihab|saglik|grip|enfeksiyon|izinli|dinlendir|kadro disi|lisans|statu)", RegexOptions.None, 1000)]
    private static partial Regex KindPattern();

    [GeneratedRegex(@"\b(?:sakat|ameliyat|kirik|kirig)", RegexOptions.None, 1000)]
    private static partial Regex InjuredPattern();

    [GeneratedRegex(@"\b(?:cezali|cezasi|kirmizi kart|sari kart)", RegexOptions.None, 1000)]
    private static partial Regex SuspendedPattern();

    [GeneratedRegex(@"\b(?:hasta(?!ne)|rahatsiz|iltihap|iltihab|saglik|grip|enfeksiyon)", RegexOptions.None, 1000)]
    private static partial Regex IllPattern();

    [GeneratedRegex(@"^(?:\w{4,}l[iu]|kaptan|kaleci|ayrica|sakat|yildiz|golcu|stoper|forvet|futbolcu)$", RegexOptions.None, 1000)]
    private static partial Regex TitlePattern();

    [GeneratedRegex(@"^ ?'(?:(?<from>[dt][ae]n)\b|[a-z]+(?<also> yani sira)?)", RegexOptions.None, 1000)]
    private static partial Regex SuffixPattern();

    // Büyük harf arandığı için özgün metinde; "Trossard maçta" başka maç değildir.
    [GeneratedRegex(@"(?<name>(?:\p{Lu}[\p{L}'’]+\s+){1,3})(?:ile\s+(?:oyna|yap)|maçı|karşısında|karşılaşması|mücadelesi|önünde|deplasmanı)", RegexOptions.None, 1000)]
    private static partial Regex OtherMatchPattern();
}
