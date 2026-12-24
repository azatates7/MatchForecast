using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Referees;

/// <summary>
/// Süper Lig ve 1. Lig takımlarının bu sezonki gollerinin türü (ayak, kafa, penaltı), TFF'nin fikstür ve maç sayfalarından.
/// </summary>
/// <remarks>
/// - Fikstür sayfası ligin tüm maçlarını skoruyla ve sayfa numarasıyla verir; ListKeepFor'da bir okunur.
/// - Oynanmış maçın sayfası bir kez okunur ve MatchKeepFor boyunca saklanır (V2 ile ortak kayıt).
/// - Gol sayısı skorla uyuşmayan sayfa sayılmaz. Sayfada korner ve serbest vuruş bilgisi yoktur.
/// - Fail-open: sayfa okunamazsa o maç atlanır; MinMatches maçtan azı okunabildiyse sonuç verilmez.
/// - Referees:MatchPageUrl boşsa okunmaz.
/// </remarks>
public sealed partial class GoalTypePages(IHttpClientFactory http, IRedisCacheService cache, IConfiguration configuration, ILogger<GoalTypePages> logger)
{
    public const string SeasonPageUrl = "https://www.tff.org/default.aspx?pageID=";

    private const int MinMatches = 3;
    private const int Parallelism = 4;
    private const char OwnGoal = 'K';
    private static readonly TimeSpan ListKeepFor = TimeSpan.FromHours(6);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MatchKeepFor = TimeSpan.FromDays(120);

    // API-Football lig numarası => TFF'nin fikstür sayfası.
    private static readonly Dictionary<int, int> SeasonPages = new() { [203] = 198, [204] = 142 };

    /// <summary>
    /// Fikstürdeki oynanmış bir maç.
    /// </summary>
    /// <param name="PageId">Maç sayfasının numarası.</param>
    /// <param name="Home">Ev sahibi (sponsor adıyla olabilir).</param>
    /// <param name="Away">Deplasman.</param>
    /// <param name="HomeGoals">Ev sahibinin golü.</param>
    /// <param name="AwayGoals">Deplasmanın golü.</param>
    public sealed record Played(int PageId, string Home, string Away, int HomeGoals, int AwayGoals);

    /// <summary>
    /// Maçın gol türleri; her gol bir harf (F: ayak, H: kafa, P: penaltı, K: kendi kalesine; rakibin hanesine yazılır).
    /// </summary>
    /// <param name="Home">Ev sahibinin golleri.</param>
    /// <param name="Away">Deplasmanın golleri.</param>
    public sealed record Codes(string Home, string Away);

    /// <summary>
    /// Takımın bu sezonki lig gollerinin türü.
    /// </summary>
    /// <param name="team">Takımın bizdeki adı.</param>
    /// <param name="leagueId">Oynadığı lig (API-Football); bilinmiyorsa null.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Gol türleri; lig kapsam dışıysa ya da veri yetersizse null.</returns>
    public async Task<GoalTypes?> FindAsync(string team, int? leagueId, CancellationToken cancellationToken)
    {
        var url = configuration["Referees:MatchPageUrl"] ?? LineupPages.DefaultPageUrl;
        if (leagueId is not { } league || !SeasonPages.TryGetValue(league, out var page) || string.IsNullOrWhiteSpace(url))
            return null;

        var matches = await PlayedAsync(page, cancellationToken);
        if (ClubName(matches, team) is not { } club)
            return null;

        var own = matches.Where(m => m.Home == club || m.Away == club).ToList();
        var codes = new string?[own.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, own.Count), new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken },
            async (i, token) => codes[i] = await CodesAsync(url, own[i], token) is { } found ? own[i].Home == club ? found.Home : found.Away : null);

        return Count(codes.OfType<string>().ToList());
    }

    private async Task<IReadOnlyList<Played>> PlayedAsync(int page, CancellationToken cancellationToken)
    {
        var key = CacheKeys.GoalTypeMatches(page);
        if (await cache.GetAsync<List<Played>>(key) is { } known)
            return known;

        var matches = await ReadAsync($"{SeasonPageUrl}{page}", cancellationToken) is { } html ? ParseMatches(html) : [];
        await cache.SetAsync(key, matches, matches.Count > 0 ? ListKeepFor : RetryInterval);

        return matches;
    }

    private async Task<Codes?> CodesAsync(string url, Played match, CancellationToken cancellationToken)
    {
        var key = CacheKeys.GoalTypesOfMatch(match.PageId);
        if (await cache.GetAsync<Codes>(key) is { } known)
            return known;

        if (await ReadAsync($"{url}{match.PageId}", cancellationToken) is not { } html)
            return null;

        var codes = ParseCodes(html);
        if (!FitsScore(codes, match))
            return null;

        await cache.SetAsync(key, codes, MatchKeepFor);

        return codes;
    }

    private async Task<string?> ReadAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var client = http.CreateClient(nameof(RefereePages));

            return CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetString(await client.GetByteArrayAsync(url, cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("TFF page {Url} could not be read; goal types are incomplete: {Message}", url, ex.Message);

            return null;
        }
    }

    /// <summary>
    /// Fikstür sayfasındaki oynanmış maçlar.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <returns>Skoru yazan maçlar.</returns>
    public static IReadOnlyList<Played> ParseMatches(string html) =>
        MatchPattern().Matches(html).Select(m => new Played(int.Parse(m.Groups[2].Value), Text(m.Groups[1].Value), Text(m.Groups[5].Value),
            int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value))).DistinctBy(m => m.PageId).ToList();

    /// <summary>
    /// Maç sayfasındaki gol türleri.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <returns>İki takımın golleri; golsüz takımda boş metin.</returns>
    public static Codes ParseCodes(string html)
    {
        var goals = GoalPattern().Matches(html);

        return new Codes(Of("1"), Of("2"));

        string Of(string team) => string.Concat(goals.Where(m => m.Groups[1].Value == team).Select(m => m.Groups[2].Value));
    }

    /// <summary>
    /// Goller maçın skorunu veriyor mu; kendi kalesine gol, atan oyuncunun takımında listelenir.
    /// </summary>
    /// <param name="codes">Gol türleri.</param>
    /// <param name="match">Fikstürdeki maç.</param>
    /// <returns>Uyuşuyorsa true.</returns>
    public static bool FitsScore(Codes codes, Played match)
    {
        return Goals(codes.Home, codes.Away) == match.HomeGoals && Goals(codes.Away, codes.Home) == match.AwayGoals;

        static int Goals(string own, string other) => own.Count(c => c != OwnGoal) + other.Count(c => c == OwnGoal);
    }

    /// <summary>
    /// Takımın sayfadaki adı.
    /// </summary>
    /// <param name="matches">Ligin oynanmış maçları.</param>
    /// <param name="team">Takımın bizdeki adı.</param>
    /// <returns>En çok uyan ad; hiçbiri ya da birden fazlası aynı derecede uyuyorsa null.</returns>
    public static string? ClubName(IReadOnlyList<Played> matches, string team)
    {
        var best = matches.SelectMany(m => new[] { m.Home, m.Away }).Distinct()
            .Select(name => (Name: name, Score: TeamMentions.Score(TeamMentions.Tokens(name), team, "")))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Take(2).ToList();

        return best.Count == 0 || (best.Count == 2 && best[0].Score <= best[1].Score) ? null : best[0].Name;
    }

    /// <summary>
    /// Takımın gollerini türüne göre sayar.
    /// </summary>
    /// <param name="matches">Takımın maç maç gol harfleri.</param>
    /// <returns>Sayılar; maç sayısı yetersizse null.</returns>
    public static GoalTypes? Count(IReadOnlyList<string> matches)
    {
        return matches.Count < MinMatches ? null : new GoalTypes(matches.Count, Of('F'), Of('H'), Of('P'));

        int Of(char code) => matches.Sum(m => m.Count(c => c == code));
    }

    private static string Text(string html) => string.Join(' ', WebUtility.HtmlDecode(html).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex("kulupId=\\d+\">([^<]+)</a></td>\\s*<td[^>]*><a href=\"[^\"]*macId=(\\d+)\">\\s*(\\d+)\\s*-\\s*(\\d+)\\s*</a></td>\\s*<td[^>]*><a href=\"[^\"]*kulupId=\\d+\">([^<]+)</a>")]
    private static partial Regex MatchPattern();

    [GeneratedRegex("grdTakim([12])_rptGoller_ctl\\d+_lblGol\"[^>]*>[^<]*\\(([A-Z])\\)\\s*<")]
    private static partial Regex GoalPattern();
}
