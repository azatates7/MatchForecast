using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Common.Extensions;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Matches;

/// <summary>
/// Türkiye liglerinin (Süper Lig, 1. Lig, 2. Lig) güncel teknik direktörleri, Transfermarkt'ın lig sayfalarından.
/// </summary>
/// <remarks>
/// - Neden: API-Football'un kaydı aylarca eski kalabiliyor, alt liglerde ilk 11 de yayımlanmıyor. Elle liste tutulmaz.
/// - Sayfalar en sık RefreshInterval'de bir okunur; "Görev süresi" hocanın başladığı günü verir. Hoca yalnızca o günden sonraki maçlarda kullanılır.
/// - Hoca değişince eski kayıt silinmez, yenisi eklenir: eski maçlar kendi hocasını göstermeye devam eder.
/// - 2. Lig sayfaları görevinden alınanları da listeler: yerine gelen yoksa Coach null'dur ve ad boş gösterilir (ayrılan hoca gösterilmez).
/// - Fail-open: okunamayan sayfa ötekileri etkilemez; SeenFor boyunca görülmeyen kayıt (sayfa kapandı, kulüp lig değiştirdi) kullanılmaz.
/// - Adresler Coaches:PageUrls (virgülle ayrılır); boşsa okunmaz. Kayıt V2 ile ortaktır (CoachPages.java).
/// </remarks>
public sealed partial class CoachPages(
    IHttpClientFactory http,
    IRedisCacheService cache,
    IConfiguration configuration,
    IOptions<OddsProviderOptions> oddsOptions,
    ILogger<CoachPages> logger,
    TimeProvider clock)
{
    public const string DefaultPageUrls = "https://www.transfermarkt.com.tr/super-lig/trainer/pokalwettbewerb/TR1,"
        + "https://www.transfermarkt.com.tr/super-lig/trainer/pokalwettbewerb/TR2,"
        + "https://www.transfermarkt.com.tr/2-lig-kirmizi/trainervergleich/wettbewerb/TR3A,"
        + "https://www.transfermarkt.com.tr/2-lig-kirmizi/trainervergleich/wettbewerb/TR3B";

    private const string Turkey = "Turkey";
    private const string Spor = "spor";

    // Bir lig sayfasında bundan az hoca okunduysa sayfanın biçimi değişmiştir; okunamadı sayılır.
    private const int MinCoaches = 10;
    private const int SeenForDays = 14;

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(12);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(400);

    // Kulüp adında ayırt edici olmayan sözcükler.
    private static readonly HashSet<string> Noise = ["fk", "sk", "jk", "fc", "as", "bb", "spor", "kulubu", "s", "k", "a"];

    /// <summary>
    /// Bir kulübün hocası.
    /// </summary>
    /// <param name="Club">Transfermarkt'taki kulüp adı.</param>
    /// <param name="Coach">Hoca; görevden alındı ve yerine gelen yoksa null.</param>
    /// <param name="Since">Göreve başladığı gün (boşalan görevde fark edildiği gün).</param>
    /// <param name="TransfermarktId">Hocanın Transfermarkt numarası.</param>
    /// <param name="Seen">Sayfada en son görüldüğü gün.</param>
    public sealed record Entry(string Club, string? Coach, DateOnly Since, int? TransfermarktId, DateOnly Seen);

    /// <summary>
    /// Takımın maç günündeki hocası; süresi geldiyse önce sayfalar okunur.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="team">Maçın takımlarından biri.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Kayıt (Coach null ise görev boş); takım sayfalarda yoksa null.</returns>
    public async Task<Entry?> FindAsync(MatchSummary match, string team, CancellationToken cancellationToken = default) =>
        Find(await GetAsync(cancellationToken), team, match.Country, IstanbulTime.LocalDate(match.Kickoff));

    /// <summary>
    /// Hocanın Transfermarkt numarası; yalnızca bilinen kayıtlardan, sayfa okunmaz.
    /// </summary>
    /// <param name="name">Ekrandaki hoca adı.</param>
    /// <returns>Numara; bilinmiyorsa null.</returns>
    public async Task<int?> TransfermarktIdAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var words = TeamMentions.Tokens(name);

        return (await StoredAsync()).LastOrDefault(e => e.Coach is not null && TeamMentions.Tokens(e.Coach).SequenceEqual(words))?.TransfermarktId;
    }

    /// <summary>
    /// Soyadlar (son sözcük) aksan ve büyük / küçük harf dışında aynı mı ("E. Belozoglu" / "Emre Belözoğlu").
    /// </summary>
    /// <param name="a">Ad (kısaltma olabilir).</param>
    /// <param name="b">Ad; null olabilir.</param>
    /// <returns>Aynıysa true.</returns>
    public static bool SameSurname(string a, string? b) => b is not null && TeamMentions.Tokens(a).LastOrDefault() == TeamMentions.Tokens(b).LastOrDefault();

    private async Task<List<Entry>> StoredAsync() => await cache.GetAsync<List<Entry>>(CacheKeys.CoachPages) ?? [];

    private async Task<IReadOnlyList<Entry>> GetAsync(CancellationToken cancellationToken)
    {
        var known = await StoredAsync();
        // Sayfaları aynı anda tek istek okur; diğerleri bilinen kayıtlarla devam eder.
        if (string.IsNullOrWhiteSpace(oddsOptions.Value.ApiKey) || !await cache.TryLockAsync(CacheKeys.CoachPagesChecked, RetryInterval))
            return known;

        var today = IstanbulTime.LocalDate(clock.GetUtcNow());
        var urls = (configuration["Coaches:PageUrls"] ?? DefaultPageUrls).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var pages = await Task.WhenAll(urls.Select(url => ReadAsync(url, today, cancellationToken)));
        var merged = Merge(known, pages.SelectMany(page => page ?? []));
        if (pages.Any(page => page is not null))
            await cache.SetAsync(CacheKeys.CoachPages, merged, KeepFor);

        if (pages.All(page => page is not null))
            await cache.SetAsync(CacheKeys.CoachPagesChecked, true, RefreshInterval);

        return merged;
    }

    // Okunamayan ya da biçimi tanınmayan sayfa null (yakında yeniden denenir).
    private async Task<IReadOnlyList<Entry>?> ReadAsync(string url, DateOnly today, CancellationToken cancellationToken)
    {
        try
        {
            using var client = http.CreateClient(nameof(CoachPages));
            var entries = Parse(await client.GetStringAsync(url, cancellationToken), today);
            if (entries.Count(e => e.Coach is not null) >= MinCoaches)
                return entries;

            logger.LogWarning("Coach page {Url} has an unexpected format.", url);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Coach page {Url} could not be read.", url);
        }

        return null;
    }

    /// <summary>
    /// Lig sayfasındaki güncel hocalar; "Görevinden alınan" tablosundaki kulübün güncel hocası yoksa görev boş sayılır.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <param name="today">Bugün (görev süresinden başlangıç günü hesaplanır).</param>
    /// <returns>Kulüp başına bir kayıt.</returns>
    public static IReadOnlyList<Entry> Parse(string html, DateOnly today)
    {
        var parts = RemovedPattern().Split(html, 2);
        var entries = new Dictionary<string, Entry>();
        foreach (var row in Rows(parts[0]))
        {
            var coach = CoachPattern().Match(row);
            var club = ClubPattern().Match(row);
            if (coach.Success && club.Success)
                entries.TryAdd(Text(club), new Entry(Text(club), Text(coach, 2), Since(row, today), int.Parse(coach.Groups[1].Value, CultureInfo.InvariantCulture), today));
        }

        // Görevinden alınanın satırında önce şu anki, sonra ayrıldığı kulüp yazar.
        foreach (var row in parts.Length > 1 ? Rows(parts[1]) : [])
        {
            var clubs = ClubPattern().Matches(row);
            if (clubs.Count >= 2)
                entries.TryAdd(Text(clubs[1]), new Entry(Text(clubs[1]), null, today, null, today));
        }

        return [.. entries.Values];
    }

    /// <summary>
    /// Yeni okunanları bilinenlere ekler: hoca aynıysa kayıt kalır (görüldüğü gün yenilenir), değiştiyse yeni kayıt sona eklenir.
    /// </summary>
    /// <param name="known">Bilinen kayıtlar.</param>
    /// <param name="read">Sayfalardan okunanlar.</param>
    /// <returns>Birleşik kayıtlar (kulübün en yenisi en sonda).</returns>
    public static IReadOnlyList<Entry> Merge(IReadOnlyList<Entry> known, IEnumerable<Entry> read)
    {
        var merged = known.ToList();
        foreach (var entry in read)
        {
            var last = merged.FindLastIndex(e => e.Club == entry.Club);
            if (last >= 0 && merged[last].Coach == entry.Coach)
                merged[last] = merged[last] with { Seen = entry.Seen };
            else
                merged.Add(entry);
        }

        return merged;
    }

    /// <summary>
    /// Takımın o günkü kaydı.
    /// </summary>
    /// <param name="entries">Kayıtlar.</param>
    /// <param name="team">API-Football takım adı.</param>
    /// <param name="country">Maçın ülkesi; Türkiye değilse (Avrupa kupaları) yalnızca birebir aynı ad eşleşir.</param>
    /// <param name="day">Maçın günü (İstanbul).</param>
    /// <returns>Kayıt; kulüp bulunamazsa ya da o gün için bilgi yoksa null.</returns>
    public static Entry? Find(IReadOnlyList<Entry> entries, string team, string? country, DateOnly day)
    {
        var club = ClubOf(entries.Select(e => e.Club).Distinct(), team, string.Equals(country, Turkey, StringComparison.OrdinalIgnoreCase));

        return entries.LastOrDefault(e => e.Club == club && e.Since <= day) is { } entry && day <= entry.Seen.AddDays(SeenForDays) ? entry : null;
    }

    /*
     * Kulüp adı eşleştirme, sırayla: aynı sözcükler ("Beşiktaş JK" / "Besiktas"); "spor" eki dışında aynı ("Bodrum FK" / "Bodrumspor"); biri ötekinin parçası ("Çaykur Rizespor" / "Rizespor").
     * Bir adımda birden çok kulüp uyarsa eşleşme yok sayılır: yanlış hoca göstermektense öteki kaynaklara düşülür.
     */
    private static string? ClubOf(IEnumerable<string> clubs, string team, bool turkish)
    {
        var name = Words(team);
        var all = clubs.Select(club => (Club: club, Words: Words(club))).ToList();
        Func<HashSet<string>, bool>[] steps = turkish
            ? [name.SetEquals, words => Stems(words).SetEquals(Stems(name)), words => IsPart(words, name)]
            : [name.SetEquals];
        if (name.Count == 0)
            return null;

        foreach (var step in steps)
        {
            var found = all.Where(c => step(c.Words)).Take(2).ToList();
            if (found.Count > 0)
                return found.Count == 1 ? found[0].Club : null;
        }

        return null;
    }

    private static bool IsPart(HashSet<string> club, HashSet<string> team)
    {
        // Altyapı, ikinci takım ve kadın takımı A takımı değildir; "1922 Konyaspor" da Konyaspor değildir.
        if (team.Any(w => SquadPattern().IsMatch(w) || (YearPattern().IsMatch(w) && !club.Contains(w))))
            return false;

        var common = club.Intersect(team).ToList();

        return common.Count == Math.Min(club.Count, team.Count) && common.Any(w => w.Length > 3 && !char.IsDigit(w[0]));
    }

    // "24Erzincanspor" => "24", "erzincanspor".
    private static HashSet<string> Words(string name) =>
        [.. TeamMentions.Tokens(DigitsBeforeLetterPattern().Replace(name, "$1 ")).Where(w => !Noise.Contains(w))];

    private static HashSet<string> Stems(HashSet<string> words) =>
        [.. words.Select(w => w.Length > Spor.Length + 2 && w.EndsWith(Spor, StringComparison.Ordinal) ? w[..^Spor.Length] : w)];

    // Tablo sayfanın sonundaki içerikten ayrılır; iç içe tablo </tr> içerdiği için satırlar başlangıçlarından bölünür.
    private static IEnumerable<string> Rows(string html) => RowPattern().Split(html).Skip(1).Select(row => row.Split("</tbody>")[0]);

    private static string Text(Match match, int group = 1) => WebUtility.HtmlDecode(match.Groups[group].Value).Trim();

    // "01 yıl 05 ay 22 gün" => bugünden o kadar önce.
    private static DateOnly Since(string row, DateOnly today)
    {
        int Count(string unit) => Regex.Match(row, $@"(\d+) {unit}\b") is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

        return today.AddYears(-Count("yıl")).AddMonths(-Count("ay")).AddDays(-Count("gün"));
    }

    [GeneratedRegex(@"<h[12][^>]*>\s*Görevinden alınan")]
    private static partial Regex RemovedPattern();

    [GeneratedRegex("<tr class=\"?(?:odd|even)\"?>")]
    private static partial Regex RowPattern();

    [GeneratedRegex("href=\"/[^\"]*/profil/trainer/(\\d+)\">([^<]+)</a>")]
    private static partial Regex CoachPattern();

    [GeneratedRegex("title=\"([^\"]+)\" href=\"/[^\"]*/startseite/verein/\\d+\"")]
    private static partial Regex ClubPattern();

    [GeneratedRegex(@"(\d)(?=\p{L})")]
    private static partial Regex DigitsBeforeLetterPattern();

    [GeneratedRegex(@"^(u\d\d|w|b|ii|iii|women|kadin|reserves?|youth)$")]
    private static partial Regex SquadPattern();

    [GeneratedRegex(@"^\d{3,}$")]
    private static partial Regex YearPattern();
}
