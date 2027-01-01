using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Common.Extensions;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Matches;

/// <summary>
/// Maçların yayıncı kanalı, yayıncıların kendi sayfalarından: Türkiye Kupası (A Spor fikstürü) ve beIN SPORTS'un haftalık listesindeki ligler (Competitions).
/// </summary>
/// <remarks>
/// - Sayfalar en sık RefreshInterval'de bir okunur ve bugünün ve yarının maçlarıyla (lig, gün, takım adı) eşleştirilir; ek API-Football isteği gerekmez (günün listesi önbellektedir).
/// - Sonuç fikstür numarası => kanal olarak saklanır. Biten maç sayfadan düştüğü için eski kayıtlar korunur, yenileri üzerine yazılır.
/// - Öncelik: bu sayfalar, araştırmanın (Gemini) bulduğu kanal, ligin varsayılan kanalı (WithDefault).
/// - Fail-open: okunamayan sayfa ötekini etkilemez; son bilinen kanallar kullanılır, RetryInterval sonra yeniden denenir.
/// - Adresler Broadcasts:CupPageUrl ve Broadcasts:LeaguePageUrl; boş olan okunmaz. Kayıt V2 ile ortaktır (BroadcastPages.java).
/// </remarks>
public sealed partial class BroadcastPages(
    IHttpClientFactory http,
    IServiceScopeFactory scopes,
    IRedisCacheService cache,
    IConfiguration configuration,
    IOptions<OddsProviderOptions> oddsOptions,
    ILogger<BroadcastPages> logger,
    TimeProvider clock)
{
    public const string DefaultCupPageUrl = "https://www.aspor.com.tr/turkiye-kupasi/fikstur";

    // Sondaki numara haftalık artmaz: beIN SPORTS aynı sayfayı günceller.
    public const string DefaultLeaguePageUrl = "https://beinsports.com.tr/haber/bu-hafta-hangi-mac-hangi-kanalda-23";

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(3);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>
    /// Sayfadaki turnuva.
    /// </summary>
    /// <param name="Heading">beIN SPORTS başlığının sonu, sade biçimde ("TRENDYOL SÜPER LİG - (17. HAFTA)" =&gt; "super lig").</param>
    /// <param name="Country">API-Football ülkesi.</param>
    /// <param name="League">API-Football lig adı, sade biçimde.</param>
    public sealed record Competition(string Heading, string Country, string League);

    public static readonly Competition TurkishCup = new("turkiye kupasi", "Turkey", "cup");

    // Listede olmayan başlıklar (basketbol, hentbol, "PREMIER LEAGUE EXTRA") atlanır: aynı kulübün başka daldaki maçı karışmasın.
    private static readonly Competition[] Competitions =
    [
        new("super lig", "Turkey", "super lig"),
        new("1 lig", "Turkey", "1 lig"),
        new("premier league", "England", "premier league"),
        new("championship", "England", "championship"),
        new("liga portugal", "Portugal", "primeira liga"),
        new("ligue 1", "France", "ligue 1"),
        new("ligue 2", "France", "ligue 2")
    ];

    /// <summary>
    /// Kanalı bilinmeyen ya da yalnızca Sky Sports (İngiltere) olarak bulunan İngiltere Championship maçında Türkiye'deki yayıncı da yazılır: "S Sport Plus, Sky Sports".
    /// Yalnızca gösterilirken eklenir, tahmine kaydedilmez; kanal sonradan bulunursa onun yerini alır.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="channel">Yayıncının sayfasında ya da araştırmada bulunan kanal; yoksa null.</param>
    /// <returns>Gösterilecek kanal; bilinmiyorsa ve ligin varsayılanı yoksa null.</returns>
    public static string? WithDefault(MatchSummary match, string? channel) =>
        string.Equals(match.Country, "England", StringComparison.OrdinalIgnoreCase) && string.Equals(match.League, "Championship", StringComparison.OrdinalIgnoreCase)
        && (string.IsNullOrWhiteSpace(channel) || string.Equals(channel.Trim(), "Sky Sports", StringComparison.OrdinalIgnoreCase))
            ? "S Sport Plus, Sky Sports"
            : channel;

    private static readonly HashSet<string> OtherSports = ["basketbol", "voleybol", "hentbol", "kadin", "kadinlar"];

    /// <summary>
    /// Sayfadaki bir maç.
    /// </summary>
    /// <param name="Competition">Turnuva.</param>
    /// <param name="Kickoff">Başlama zamanı (Türkiye saati).</param>
    /// <param name="HomeTeam">Ev sahibi (sponsor adıyla olabilir).</param>
    /// <param name="AwayTeam">Deplasman.</param>
    /// <param name="Channel">Kanal.</param>
    public sealed record Listing(Competition Competition, DateTime Kickoff, string HomeTeam, string AwayTeam, string Channel);

    /// <summary>
    /// Fikstür numarasına göre kanallar; süresi geldiyse önce sayfalar okunur.
    /// </summary>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Kanallar; bilinmiyorsa boş.</returns>
    public async Task<IReadOnlyDictionary<int, string>> GetAsync(CancellationToken cancellationToken = default)
    {
        var known = await cache.GetAsync<Dictionary<int, string>>(CacheKeys.BroadcastPages) ?? [];
        if (string.IsNullOrWhiteSpace(oddsOptions.Value.ApiKey))
            return known;

        // Sayfaları aynı anda tek istek okur; diğerleri bilinen kanallarla devam eder.
        if (!await cache.TryLockAsync(CacheKeys.BroadcastPagesChecked, RetryInterval))
            return known;

        try
        {
            var pages = await Task.WhenAll(
                ReadAsync(configuration["Broadcasts:CupPageUrl"] ?? DefaultCupPageUrl, ParseCup, cancellationToken),
                ReadAsync(configuration["Broadcasts:LeaguePageUrl"] ?? DefaultLeaguePageUrl, ParseLeagues, cancellationToken));
            var listings = pages.SelectMany(page => page ?? []).ToList();

            await using var scope = scopes.CreateAsyncScope();
            var odds = scope.ServiceProvider.GetRequiredService<IOddsProvider>();
            var today = IstanbulTime.LocalDate(clock.GetUtcNow());
            foreach (var date in new[] { today, today.AddDays(1) }.Where(d => listings.Any(l => DateOnly.FromDateTime(l.Kickoff) == d)))
            {
                foreach (var (fixtureId, channel) in Match(listings, await odds.GetMatchesAsync(date, cancellationToken)))
                    known[fixtureId] = channel;
            }

            await cache.SetAsync(CacheKeys.BroadcastPages, known, KeepFor);
            if (pages.All(page => page is not null))
                await cache.SetAsync(CacheKeys.BroadcastPagesChecked, true, RefreshInterval);

            logger.LogInformation("Broadcaster pages read: {Listings} listings, {Known} channels known.", listings.Count, known.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Broadcaster pages could not be matched; known channels are used.");
        }

        return known;
    }

    // Okunamayan sayfa null (yakında yeniden denenir); adresi boş olan sayfa boş liste.
    private async Task<IReadOnlyList<Listing>?> ReadAsync(string url, Func<string, IReadOnlyList<Listing>> parse, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url))
            return [];

        try
        {
            using var client = http.CreateClient(nameof(BroadcastPages));

            return parse(await client.GetStringAsync(url, cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Broadcaster page {Url} could not be read.", url);

            return null;
        }
    }

    /// <summary>
    /// A Spor'un Türkiye Kupası fikstürünü okur; zamanı, iki takımı ya da kanalı okunamayan satır atlanır.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <returns>Kanalı belli maçlar.</returns>
    public static IReadOnlyList<Listing> ParseCup(string html)
    {
        var listings = new List<Listing>();
        foreach (var frame in html.Split("class=\"fixFrame").Skip(1).Select(WebUtility.HtmlDecode))
        {
            var teams = CupTeamPattern().Matches(frame!);
            var channel = CupChannelPattern().Match(frame!);
            if (teams.Count >= 2 && channel.Success && Kickoff(CupDatePattern().Match(frame!).Groups[1].Value, CupHourPattern().Match(frame!).Groups[1].Value) is { } kickoff)
                listings.Add(new Listing(TurkishCup, kickoff, teams[0].Groups[1].Value, teams[1].Groups[1].Value, channel.Groups[1].Value.Trim()));
        }

        return listings;
    }

    /// <summary>
    /// beIN SPORTS'un haftalık listesini okur: turnuva başlığı, gün ve "saat | EV SAHİBİ - DEPLASMAN | kanal" (eskiden "... (kanal)") satırları. Yalnızca Competitions'taki ligler alınır.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <returns>Kanalı belli maçlar.</returns>
    public static IReadOnlyList<Listing> ParseLeagues(string html)
    {
        var listings = new List<Listing>();
        Competition? competition = null;
        var date = "";
        var text = TagPattern().Replace(LineBreakPattern().Replace(ScriptPattern().Replace(html, ""), "\n"), "");
        foreach (var line in WebUtility.HtmlDecode(text).Replace('\u00a0', ' ').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (LeagueMatchPattern().Match(line) is { Success: true } match)
            {
                if (competition is not null && Kickoff(date, match.Groups[1].Value) is { } kickoff)
                    listings.Add(new Listing(competition, kickoff, match.Groups[2].Value, match.Groups[3].Value, Channel(match.Groups[4].Value)));
            }
            else if (LeagueDatePattern().Match(line) is { Success: true } day)
            {
                date = day.Groups[1].Value;
            }
            else
            {
                // Diğer her satır yeni bir bölümdür; tanınmayan bölümün maçları önceki lige yazılmaz.
                competition = CompetitionOf(line);
                date = "";
            }
        }

        return listings;
    }

    private static Competition? CompetitionOf(string heading)
    {
        var words = TeamMentions.Tokens(RoundPattern().Replace(heading, ""));
        var name = " " + string.Join(' ', words);

        return words.Any(OtherSports.Contains) ? null : Competitions.FirstOrDefault(c => name.EndsWith(" " + c.Heading, StringComparison.Ordinal));
    }

    // "beIN SPORTS 3 - 4K" => "beIN SPORTS 3"; "A & B" => "A, B".
    private static string Channel(string text) => ResolutionPattern().Replace(text, "").Replace(" & ", ", ").Trim();

    private static DateTime? Kickoff(string date, string hour) =>
        DateTime.TryParseExact($"{date} {hour}", "d MMMM yyyy HH:mm", Turkish, DateTimeStyles.None, out var kickoff) ? kickoff : null;

    /// <summary>
    /// Sayfalardaki maçları günün maçlarıyla eşleştirir: aynı turnuva ve gün, takım adları en çok uyan maç ("Çaykur Rizespor" =&gt; "Rizespor").
    /// İki takım da tanınmalıdır; yalnızca biri tanınıyorsa ("Vitoria SC" / "Guimaraes") başlama saati de aynı olmalıdır.
    /// </summary>
    /// <param name="listings">Sayfalardaki maçlar.</param>
    /// <param name="matches">Günün maçları.</param>
    /// <returns>Fikstür numarası =&gt; kanal.</returns>
    public static IReadOnlyDictionary<int, string> Match(IReadOnlyList<Listing> listings, IReadOnlyList<MatchSummary> matches)
    {
        var channels = new Dictionary<int, string>();
        foreach (var match in matches)
        {
            var best = listings.Where(l => Covers(l.Competition, match))
                .Select(l => (l.Channel, Score: Score(l, match)))
                .OrderByDescending(x => x.Score)
                .FirstOrDefault();
            if (best.Score > 0)
                channels[match.Id] = best.Channel;
        }

        return channels;
    }

    private static bool Covers(Competition competition, MatchSummary match) =>
        competition == TurkishCup
            ? PopularLeagues.IsTurkishCup(match)
            : string.Equals(match.Country, competition.Country, StringComparison.OrdinalIgnoreCase)
                && string.Join(' ', TeamMentions.Tokens(match.League)) == competition.League;

    private static double Score(Listing listing, MatchSummary match)
    {
        var kickoff = TimeZoneInfo.ConvertTime(match.Kickoff, IstanbulTime.Zone).DateTime;
        if (kickoff.Date != listing.Kickoff.Date)
            return 0;

        var home = TeamMentions.Score(TeamMentions.Tokens(listing.HomeTeam), match.HomeTeam, "");
        var away = TeamMentions.Score(TeamMentions.Tokens(listing.AwayTeam), match.AwayTeam, "");

        return (home > 0 && away > 0) || kickoff == listing.Kickoff ? home + away : 0;
    }

    [GeneratedRegex("""class="info">\s*(\d{1,2} \p{L}+ \d{4})""")]
    private static partial Regex CupDatePattern();

    [GeneratedRegex("""class="hour">\s*(\d{2}:\d{2})""")]
    private static partial Regex CupHourPattern();

    [GeneratedRegex("""class="team">\s*([^<]+?)\s*</span>""")]
    private static partial Regex CupTeamPattern();

    [GeneratedRegex("""class="channel">\s*<img[^>]*\salt="([^"]+)"[^>]*>""")]
    private static partial Regex CupChannelPattern();

    [GeneratedRegex("<(script|style)[^>]*>.*?</\\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptPattern();

    [GeneratedRegex(@"<br\s*/?>|</(p|div|li|h\d)>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakPattern();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"^(\d{2}:\d{2})\s*\|\s*(.+?)\s+[-–]\s+(.+?)\s*[|(]\s*([^|()]+?)\)?$")]
    private static partial Regex LeagueMatchPattern();

    [GeneratedRegex(@"^(\d{1,2} \p{L}+ \d{4})(\s+\p{L}+)?$")]
    private static partial Regex LeagueDatePattern();

    [GeneratedRegex(@"\s*[-–]?\s*\([^)]*\)\s*$")]
    private static partial Regex RoundPattern();

    [GeneratedRegex(@"\s*-\s*4K\b", RegexOptions.IgnoreCase)]
    private static partial Regex ResolutionPattern();
}
