using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MatchForecast.Api.Services.Ask;
using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Infrastructure.Redis;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Referees;

/// <summary>
/// Türkiye lig ve kupa maçlarının resmi 11'leri ve yedekleri, TFF'nin maç sayfasından; API-Football iki takımın 11'ini vermediyse kullanılır.
/// </summary>
/// <remarks>
/// - API-Football kupa maçlarında ve alt liglerde kadroyu vermeyebilir ya da geç verir.
/// - Maçın sayfa numarası hakem atamalarıyla birlikte okunur (RefereePages.Officials.MatchPageId).
/// - Oyuncular takım kadrosuyla forma numarası ve soyadından eşlenir; kadroda bulunmayanın yalnızca adı ve numarası gösterilir. Sayfada diziliş yoktur, bu yüzden kadro saha yerine listede görünür.
/// - Bulunan kadro API-Football'un kadro önbelleğine yazılır: maç öncesi yenileme, bildirim ve ekran aynı kadroyu görür. KeepFor dolunca önce yine API'ye sorulur.
/// - Maç başına en sık CheckInterval'de bir okunur. Fail-open: sayfa okunamazsa eldeki kadro döner.
/// - Adres Referees:MatchPageUrl (sonuna sayfa numarası eklenir); boşsa okunmaz.
/// </remarks>
public sealed partial class LineupPages(
    IHttpClientFactory http,
    RefereePages refereePages,
    IRedisCacheService cache,
    IConfiguration configuration,
    ILogger<LineupPages> logger)
{
    public const string DefaultPageUrl = "https://www.tff.org/Default.aspx?pageID=29&macID=";

    private const int TeamSize = 11;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FinishedKeepFor = TimeSpan.FromHours(24);
    private static readonly string?[] PositionOrder = [SquadPlayer.Goalkeeper, SquadPlayer.Defender, SquadPlayer.Midfielder, SquadPlayer.Attacker];

    /// <summary>
    /// Sayfadaki bir oyuncu.
    /// </summary>
    /// <param name="Number">Forma numarası.</param>
    /// <param name="Name">Adı (büyük harfle).</param>
    public sealed record Listed(int? Number, string Name);

    /// <summary>
    /// Sayfadaki bir takımın kadrosu.
    /// </summary>
    /// <param name="Players">İlk 11.</param>
    /// <param name="Substitutes">Yedekler.</param>
    /// <param name="Coach">Teknik sorumlu; yoksa null.</param>
    public sealed record Sheet(IReadOnlyList<Listed> Players, IReadOnlyList<Listed> Substitutes, string? Coach);

    /// <summary>
    /// İki takımın resmi 11'i tam değilse eksik olanı TFF'nin sayfasından tamamlar.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="known">API-Football'un verdiği resmi 11'ler.</param>
    /// <param name="odds">Takım kadroları için sağlayıcı.</param>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Tamamlanan kadrolar; sayfada yoksa known.</returns>
    public async Task<IReadOnlyList<TeamLineup>> CompleteAsync(MatchSummary match, IReadOnlyList<TeamLineup> known, IOddsProvider odds, CancellationToken cancellationToken)
    {
        var url = configuration["Referees:MatchPageUrl"] ?? DefaultPageUrl;
        if (known.Count >= 2 || string.IsNullOrWhiteSpace(url) || (await refereePages.FindAsync(match, cancellationToken))?.MatchPageId is not { } pageId
            || !await cache.TryLockAsync(CacheKeys.LineupPageChecked(match.Id), CheckInterval))

            return known;

        try
        {
            using var client = http.CreateClient(nameof(RefereePages));
            var html = CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetString(await client.GetByteArrayAsync($"{url}{pageId}", cancellationToken));
            var result = new List<TeamLineup>();
            foreach (var (team, teamId, number) in new[] { (match.HomeTeam, match.HomeTeamId, 1), (match.AwayTeam, match.AwayTeamId, 2) })
            {
                if (known.FirstOrDefault(l => l.Team == team) is { } official)
                    result.Add(official);
                else if (Parse(html, number) is { } sheet)
                    result.Add(ToLineup(team, sheet, teamId is { } id ? await odds.GetSquadAsync(id, cancellationToken) ?? [] : []));
            }

            if (result.Count <= known.Count)
                return known;

            await cache.SetAsync(CacheKeys.Lineups(match.Id), result, MatchStatus.IsFinished(match.Status) ? FinishedKeepFor : KeepFor);
            logger.LogInformation("Lineups of fixture {FixtureId} were read from the TFF match page ({Teams} teams).", match.Id, result.Count);

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "TFF match page of fixture {FixtureId} could not be read.", match.Id);

            return known;
        }
    }

    /// <summary>
    /// Sayfadaki takımın kadrosu.
    /// </summary>
    /// <param name="html">Sayfanın HTML'i.</param>
    /// <param name="team">1: ev sahibi, 2: deplasman takımı.</param>
    /// <returns>Kadro; ilk 11 tam değilse null.</returns>
    public static Sheet? Parse(string html, int team)
    {
        List<Listed> players = [], substitutes = [];
        int? number = null;
        string? coach = null;
        foreach (Match m in FieldPattern().Matches(html))
        {
            if (m.Groups[1].Value != team.ToString())
                continue;

            var text = string.Join(' ', WebUtility.HtmlDecode(m.Groups[4].Value).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            switch (m.Groups[3].Value)
            {
                case "formaNo":
                    number = int.TryParse(text.TrimEnd('.'), out var n) ? n : null;
                    break;
                case "lnkOyuncu" when text.Length > 0:
                    (m.Groups[2].Value == "Kadrolar" ? players : substitutes).Add(new Listed(number, text));
                    number = null;
                    break;
                case "lnkTeknikSorumlu" when text.Length > 0:
                    coach ??= RefereePages.PersonName(text);
                    break;
            }
        }

        return players.Count == TeamSize ? new Sheet(players, substitutes, coach) : null;
    }

    /// <summary>
    /// Sayfadaki kadroyu takım kadrosuyla eşler.
    /// </summary>
    /// <param name="team">Takımın bizdeki adı.</param>
    /// <param name="sheet">Sayfadaki kadro.</param>
    /// <param name="squad">Takım kadrosu; bilinmiyorsa boş.</param>
    /// <returns>Resmi 11; kaleciden hücuma, mevkisi bilinmeyenler sonda.</returns>
    public static TeamLineup ToLineup(string team, Sheet sheet, IReadOnlyList<SquadPlayer> squad)
    {
        var used = new HashSet<int>();
        var players = sheet.Players.Select(p => ToPlayer(p, squad, used)).ToList();
        var substitutes = sheet.Substitutes.Select(p => ToPlayer(p, squad, used)).ToList();

        return new TeamLineup(team, null, players.OrderBy(p => p.Position is null ? PositionOrder.Length : Array.IndexOf(PositionOrder, p.Position)).ToList(),
            TeamLineup.Official, sheet.Coach, substitutes.Count > 0 ? substitutes : null);
    }

    // Soyadı tutmalı; ayrıca forma numarası ya da adın baş harfi aynı olmalı (numara önce gelir).
    private static LineupPlayer ToPlayer(Listed listed, IReadOnlyList<SquadPlayer> squad, HashSet<int> used)
    {
        var words = TeamMentions.Tokens(listed.Name);
        var player = squad.Where(p => !used.Contains(p.Id))
            .Select(p => (Player: p, Score: Score(listed, words, p)))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.Player).FirstOrDefault();
        if (player is not null)
        {
            used.Add(player.Id);

            return new LineupPlayer(player.Name, listed.Number ?? player.Number, player.Position, player.Id, player.Photo);
        }

        var names = RefereePages.PersonName(listed.Name).Split(' ');

        return new LineupPlayer(names.Length < 2 ? names[0] : $"{names[0][0]}. {names[^1]}", listed.Number, null);
    }

    private static int Score(Listed listed, IReadOnlyList<string> words, SquadPlayer player)
    {
        var name = TeamMentions.Tokens(player.Name);
        if (name.Count == 0 || !words.Contains(name[^1]))
            return 0;

        return (listed.Number is not null && listed.Number == player.Number ? 2 : 0) + (words.Any(w => w[0] == name[0][0]) ? 1 : 0);
    }

    // Kadrolar: ilk 11, Yedekler: yedekler, TeknikKadro: teknik sorumlu.
    [GeneratedRegex("grdTakim([12])_rpt(Kadrolar|Yedekler|TeknikKadro)_ctl\\d+_(formaNo|lnkOyuncu|lnkTeknikSorumlu)\"[^>]*>([^<]*)<")]
    private static partial Regex FieldPattern();
}
