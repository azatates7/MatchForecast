using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Common.Extensions;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Referees;

/// <summary>
/// Türkiye lig ve kupa maçlarının hakem, VAR ve AVAR atamaları, TFF'nin "Haftanın Hakemleri" sayfasından.
/// </summary>
/// <remarks>
/// - Sayfa en sık RefreshInterval'de bir okunur ve bugün ile sonraki iki günün maçlarıyla (gün, takım adı, başlama saati) eşleştirilir.
/// - Sonuç fikstür numarası => atama olarak saklanır; maç sayfadan düşse de eski kayıt korunur.
/// - Öncelik: bu sayfa, API-Football, araştırmanın (Gemini) bulduğu. Kart ortalamaları ve tarz araştırmadan gelmeye devam eder.
/// - Fail-open: sayfa okunamazsa son bilinen atamalar kullanılır, RetryInterval sonra yeniden denenir.
/// - Adres Referees:PageUrl; boşsa okunmaz. Kayıt V2 ile ortaktır (RefereePages.java).
/// </remarks>
public sealed partial class RefereePages(
    IHttpClientFactory http,
    IServiceScopeFactory scopes,
    IRedisCacheService cache,
    IConfiguration configuration,
    IOptions<OddsProviderOptions> oddsOptions,
    ILogger<RefereePages> logger,
    TimeProvider clock)
{
    public const string DefaultPageUrl = "https://www.tff.org/default.aspx?pageID=600";
    public const string Country = "tr";

    // Araştırma maça iki gün kala başlar (Absences:PreliminaryDaysAhead).
    private const int DaysAhead = 2;

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(3);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    // Sayfadaki organizasyonlar; altyapı ve kadın ligleri sayfada yoktur, aynı kulüplerin o maçları eşleşmemeli.
    private static readonly HashSet<string> Leagues = ["super lig", "1 lig", "2 lig", "3 lig", "super cup"];

    /// <summary>
    /// Bir maçın atamaları.
    /// </summary>
    /// <param name="Referee">Orta hakem.</param>
    /// <param name="Var">VAR hakemi; yoksa null.</param>
    /// <param name="Avar">AVAR; yoksa null.</param>
    /// <param name="MatchPageId">TFF'deki maç sayfasının numarası (resmi 11 için; LineupPages); eski kayıtlarda null.</param>
    public sealed record Officials(string Referee, string? Var, string? Avar, int? MatchPageId = null);

    /// <summary>
    /// Sayfadaki bir maç.
    /// </summary>
    /// <param name="Kickoff">Başlama zamanı (Türkiye saati).</param>
    /// <param name="HomeTeam">Ev sahibi (sponsor adıyla olabilir).</param>
    /// <param name="AwayTeam">Deplasman.</param>
    /// <param name="Officials">Atamalar.</param>
    public sealed record Listing(DateTime Kickoff, string HomeTeam, string AwayTeam, Officials Officials);

    /// <summary>
    /// Maçın atamaları; süresi geldiyse önce sayfa okunur.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Atamalar; Türkiye lig / kupa maçı değilse ya da bilinmiyorsa null.</returns>
    public async Task<Officials?> FindAsync(MatchSummary match, CancellationToken cancellationToken = default) =>
        Covers(match) ? (await GetAsync(cancellationToken)).GetValueOrDefault(match.Id) : null;

    private async Task<IReadOnlyDictionary<int, Officials>> GetAsync(CancellationToken cancellationToken)
    {
        var known = await cache.GetAsync<Dictionary<int, Officials>>(CacheKeys.RefereePages) ?? [];
        var url = configuration["Referees:PageUrl"] ?? DefaultPageUrl;
        // Sayfayı aynı anda tek istek okur; diğerleri bilinen atamalarla devam eder.
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(oddsOptions.Value.ApiKey)
            || !await cache.TryLockAsync(CacheKeys.RefereePagesChecked, RetryInterval))

            return known;

        try
        {
            using var client = http.CreateClient(nameof(RefereePages));
            // Sayfa windows-1254'tür; .NET bu kodlamayı kendiliğinden tanımadığı için metin burada çözülür.
            var html = CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetString(await client.GetByteArrayAsync(url, cancellationToken));
            var listings = Parse(html);
            if (listings.Count == 0)
                logger.LogWarning("Referee page {Url} has no assignments; it may be out of season or its format may have changed.", url);

            await using var scope = scopes.CreateAsyncScope();
            var odds = scope.ServiceProvider.GetRequiredService<IOddsProvider>();
            var today = IstanbulTime.LocalDate(clock.GetUtcNow());
            foreach (var date in Enumerable.Range(0, DaysAhead + 1).Select(today.AddDays).Where(d => listings.Any(l => DateOnly.FromDateTime(l.Kickoff) == d)))
            {
                foreach (var (fixtureId, officials) in Match(listings, await odds.GetMatchesAsync(date, cancellationToken)))
                    known[fixtureId] = officials;
            }

            await cache.SetAsync(CacheKeys.RefereePages, known, KeepFor);
            await cache.SetAsync(CacheKeys.RefereePagesChecked, true, RefreshInterval);
            logger.LogInformation("Referee page read: {Listings} listings, {Known} assignments known.", listings.Count, known.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Referee page {Url} could not be read; known assignments are used.", url);
        }

        return known;
    }

    /// <summary>
    /// Sayfadaki maçlar; saati ya da orta hakemi açıklanmamış maç atlanır.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <returns>Hakemi belli maçlar.</returns>
    public static IReadOnlyList<Listing> Parse(string html)
    {
        var listings = new List<Listing>();
        foreach (var row in html.Split("haftaninMaclariMaclarTarih").Skip(1))
        {
            var home = HomePattern().Match(row);
            var away = AwayPattern().Match(row);
            var roles = OfficialPattern().Matches(row).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => PersonName(g.First().Groups[2].Value));
            if (home.Success && away.Success && roles.TryGetValue("H", out var referee)
                && DateTime.TryParseExact($"{DatePattern().Match(row).Value} {HourPattern().Match(row).Groups[1].Value}", "dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var kickoff))
                listings.Add(new Listing(kickoff, WebUtility.HtmlDecode(home.Groups[1].Value).Trim(), WebUtility.HtmlDecode(away.Groups[1].Value).Trim(),
                    new Officials(referee, roles.GetValueOrDefault("V"), roles.GetValueOrDefault("A"),
                        int.TryParse(MatchPagePattern().Match(row).Groups[1].Value, out var pageId) ? pageId : null)));
        }

        return listings;
    }

    /// <summary>
    /// Büyük harfli adı düzeltir: "ALPASLAN  ŞEN" =&gt; "Alpaslan Şen".
    /// </summary>
    /// <param name="text">Sayfadaki ad.</param>
    /// <returns>Baş harfleri büyük ad.</returns>
    public static string PersonName(string text) =>
        Turkish.TextInfo.ToTitleCase(string.Join(' ', WebUtility.HtmlDecode(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLower(Turkish));

    /// <summary>
    /// Sayfadaki maçları günün maçlarıyla eşleştirir. İki takım da tanınmalıdır; yalnızca biri tanınıyorsa başlama saati de aynı olmalıdır.
    /// En çok uyan çift önce alınır ve her satır tek maça gider: yanlış hakem göstermektense atama boş kalır.
    /// </summary>
    /// <param name="listings">Sayfadaki maçlar.</param>
    /// <param name="matches">Günün maçları.</param>
    /// <returns>Fikstür numarası =&gt; atamalar.</returns>
    public static IReadOnlyDictionary<int, Officials> Match(IReadOnlyList<Listing> listings, IReadOnlyList<MatchSummary> matches)
    {
        var pairs = matches.Where(Covers)
            .SelectMany(match => listings.Select(listing => (match.Id, Listing: listing, Score: Score(listing, match))))
            .Where(pair => pair.Score > 0)
            .OrderByDescending(pair => pair.Score);
        var result = new Dictionary<int, Officials>();
        var used = new HashSet<Listing>();
        foreach (var (id, listing, _) in pairs)
        {
            if (!result.ContainsKey(id) && used.Add(listing))
                result[id] = listing.Officials;
        }

        return result;
    }

    /// <summary>
    /// Rapordaki hakemi resmi atamayla günceller. Araştırma başka bir hakem bulduysa onun istatistikleri ve VAR bilgisi atılır.
    /// </summary>
    /// <param name="report">Araştırma raporu.</param>
    /// <param name="officials">Resmi atama; bilinmiyorsa null (rapor değişmez).</param>
    /// <returns>Güncel rapor.</returns>
    public static AbsenceReport WithOfficials(AbsenceReport report, Officials? officials)
    {
        if (officials is null)
            return report;

        var referee = report.Referee is { } found && RefereeRecordBuilder.SameReferee(found.Name, officials.Referee)
            ? found
            : new RefereeInfo(officials.Referee, null, null, null, null, null, null, null);

        return report with
        {
            Referee = referee with { Name = officials.Referee, Var = officials.Var ?? referee.Var, Avar = officials.Avar ?? referee.Avar, Country = referee.Country ?? Country }
        };
    }

    private static bool Covers(MatchSummary match) =>
        PopularLeagues.IsTurkishCup(match)
        || (string.Equals(match.Country, "Turkey", StringComparison.OrdinalIgnoreCase) && Leagues.Contains(string.Join(' ', TeamMentions.Tokens(match.League).Take(2))));

    private static double Score(Listing listing, MatchSummary match)
    {
        var kickoff = TimeZoneInfo.ConvertTime(match.Kickoff, IstanbulTime.Zone).DateTime;
        if (kickoff.Date != listing.Kickoff.Date)
            return 0;

        var home = TeamMentions.Score(TeamMentions.Tokens(listing.HomeTeam), match.HomeTeam, "");
        var away = TeamMentions.Score(TeamMentions.Tokens(listing.AwayTeam), match.AwayTeam, "");

        return (home > 0 && away > 0) || kickoff == listing.Kickoff ? home + away : 0;
    }

    [GeneratedRegex(@"\d{2}\.\d{2}\.\d{4}")]
    private static partial Regex DatePattern();

    [GeneratedRegex(@">\s*(\d{2}:\d{2})\s*<")]
    private static partial Regex HourPattern();

    [GeneratedRegex("hypEvSahibi\"[^>]*>([^<]+)<")]
    private static partial Regex HomePattern();

    [GeneratedRegex("hypMisafir\"[^>]*>([^<]+)<")]
    private static partial Regex AwayPattern();

    [GeneratedRegex("macID=(\\d+)")]
    private static partial Regex MatchPagePattern();

    // H: orta hakem, V: VAR, A: AVAR (Y: yardımcı, D: dördüncü hakem kullanılmaz).
    [GeneratedRegex(@">\s*\(([HVA])\)\s*([^<]+)<")]
    private static partial Regex OfficialPattern();
}
