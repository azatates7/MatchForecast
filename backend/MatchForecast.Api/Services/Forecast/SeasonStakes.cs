using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Lig maçının takımlar için önemi, puan durumundan: şampiyonluk, üst sıralar, düşme hattı, iddiasız, şampiyon oldu, küme düştü.
 * Yalnızca çift devreli tek gruplu ligde (en az 16 takım) hesaplanır; sezonun ilk 10 maçında puanlar yakın olduğu için "Early" yazılır.
 * Ölçüm (beş lig, 2019-2025, son 6 hafta): şampiyonluğu garantileyen takım beklenenin 1,77 katı gol yedi (69 maç, iki dönemde de), bu yüzden rakibinin gol beklentisi ChampionConcedeFactor kadar artar. Düşme hattındaki (0,88) ve iddiasız (1,04) takımlarda fark aynı takımların önceki haftalarından belirgin ayrılmadı; sayıya katılmaz.
 */
public static class SeasonStakes
{
    public const string Title = "Title";
    public const string TopPlaces = "TopPlaces";
    public const string Relegation = "Relegation";
    public const string Nothing = "Nothing";
    public const string Champion = "Champion";
    public const string Relegated = "Relegated";
    public const string MidTable = "MidTable";
    public const string Early = "Early";

    public const string Europe = "Europe";
    public const string Promotion = "Promotion";

    // Ölçülen artışın (0,77) yaklaşık 0,4'ü: maç sayısı az olduğu için temkinli tutulur.
    public const double ChampionConcedeFactor = 1.3;

    private const int MinTeams = 16;
    private const int EarlyMatches = 10;
    private const int LateMatches = 10;
    private const int TitleGap = 6;
    private const int ZoneGap = 3;
    private static readonly string[] EuropeZones = ["Champions League", "Europa", "Conference"];

    /// <summary>
    /// İki takımın durumu.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="standings">Ligin puan durumu; yoksa null.</param>
    /// <returns>Ev sahibi ve deplasman; hesaplanamıyorsa boş.</returns>
    public static IReadOnlyList<TeamStakes> Of(MatchSummary match, LeagueStandings? standings)
    {
        if (standings is not { Group: null } || standings.Rows.Count < MinTeams || match.Country == "World" || ApiFootballOddsProvider.IsLeagueRound(match.Round) != true)
            return [];

        return new[] { Row(match.HomeTeamId, match.HomeTeam), Row(match.AwayTeamId, match.AwayTeam) }.OfType<TeamStakes>().ToList();

        TeamStakes? Row(int? id, string team)
        {
            var row = standings.Rows.FirstOrDefault(r => id is not null && r.TeamId == id)
                      ?? standings.Rows.FirstOrDefault(r => string.Equals(r.Team, team, StringComparison.OrdinalIgnoreCase));
            var left = row is null ? 0 : 2 * (standings.Rows.Count - 1) - row.Played;
            if (left <= 0)
                return null;

            var kind = Kind(standings.Rows, row!, left);

            var leaderGap = standings.Rows.Where(r => r != row).Max(r => r.Points) - row!.Points;
            var (zone, inTop, topGap) = TopPosition(standings.Rows, row);

            return new TeamStakes(team, kind, Level(kind, left), row.Rank, left, leaderGap, zone, inTop, topGap, StandingsForm.RelegationMargin(standings.Rows, row));
        }
    }

    // Ekrandaki puan farkı: takım Avrupa / yükselme bölgesindeyse dışındaki en yakın takıma, değilse bölgenin son takımına göre.
    private static (string? Zone, bool? InTop, int? Gap) TopPosition(IReadOnlyList<StandingRow> rows, StandingRow row)
    {
        var top = rows.Where(r => IsTop(r.Description)).ToList();
        var outside = rows.Where(r => !IsTop(r.Description)).ToList();
        if (top.Count == 0 || outside.Count == 0)
            return (null, null, null);

        var inTop = IsTop(row.Description);
        var gap = inTop ? row.Points - outside.Max(r => r.Points) : top.Min(r => r.Points) - row.Points;
        var europe = top.Any(r => EuropeZones.Any(x => r.Description!.Contains(x, StringComparison.OrdinalIgnoreCase)));

        return (europe ? Europe : Promotion, inTop, Math.Max(0, gap));
    }

    private static string Kind(IReadOnlyList<StandingRow> rows, StandingRow row, int left)
    {
        var reachable = 3 * left;
        var others = rows.Where(r => r != row).ToList();
        var lead = row.Points - others.Max(r => r.Points);
        if (lead > reachable)
            return Champion;

        var margin = StandingsForm.RelegationMargin(rows, row);
        if (margin < -reachable)
            return Relegated;

        if (row.Played < EarlyMatches)
            return Early;

        if (-lead <= Math.Min(TitleGap, reachable) && row.Rank <= 3)
            return Title;

        if (margin <= ZoneGap)
            return Relegation;

        var top = rows.Where(r => IsTop(r.Description)).ToList();
        var topGap = top.Count == 0 ? (int?)null : top.Min(r => r.Points) - row.Points;
        if (IsTop(row.Description) || topGap <= Math.Min(ZoneGap, reachable))
            return TopPlaces;

        return left <= LateMatches && margin > reachable && topGap > reachable ? Nothing : MidTable;
    }

    // Avrupa kupası, yükselme ya da play-off bölgesi (düşme play-off'u hariç).
    private static bool IsTop(string? zone) =>
        zone is not null && !zone.Contains("Relegation", StringComparison.OrdinalIgnoreCase)
        && EuropeZones.Concat(["Promotion", "Play-off"]).Any(x => zone.Contains(x, StringComparison.OrdinalIgnoreCase));

    private static string Level(string kind, int left) => kind switch
    {
        Title or Relegation => InsightLevels.High,
        TopPlaces => left <= LateMatches ? InsightLevels.High : InsightLevels.Medium,
        Nothing or Champion or Relegated => InsightLevels.Low,
        _ => InsightLevels.Medium
    };

    /// <summary>
    /// Takımın rakibinin gol beklentisinin çarpanı; yalnızca ölçülen üst liglerde.
    /// </summary>
    /// <param name="stakes">İki takımın durumu.</param>
    /// <param name="team">Takım.</param>
    /// <param name="leagueId">Maçın ligi.</param>
    /// <returns>Takım şampiyonluğu garantilediyse ChampionConcedeFactor, değilse 1.</returns>
    public static double ConcedeFactor(IReadOnlyList<TeamStakes> stakes, string team, int? leagueId) =>
        leagueId is { } league && LeagueStrength.IsTop(league) && stakes.Any(s => s.Team == team && s.Kind == Champion) ? ChampionConcedeFactor : 1;
}
