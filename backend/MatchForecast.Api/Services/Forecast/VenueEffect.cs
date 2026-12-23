using System.Globalization;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Maçın oynandığı yerin ev sahibi avantajına etkisi (GoalBaseline.WithHomeAdvantage).
 * - Tarafsız saha: süper kupa, final ve başka şehirde oynanan yarı final. Stat ev sahibinin kendi stadıysa (ör. final kendi sahasında) avantaj kalır.
 *   Türkiye Kupası'nda ilk turların adı da "Final" olabilir ve kulübün kendi şehrinde oynanır; bu yüzden tur adı tek başına yetmez.
 * - Seyircisiz maç: avantajın ClosedDoorsShare kadarı kalır (2020-21 sezonu, beş lig: ev / deplasman gol farkı diğer sezonların yaklaşık %70'i).
 */
public static class VenueEffect
{
    public const double ClosedDoorsShare = 0.7;

    private const int GermanSuperCup = 529;

    // Süper kupalar: Türkiye, İspanya, İtalya, İngiltere (Community Shield), Fransa, UEFA, Almanya.
    private static readonly HashSet<int> SuperCups = [551, 556, 547, 528, 526, 531, GermanSuperCup];

    // Final oynanan, ev sahibinin şehrinde de olsa tarafsız sayılan statlar.
    private static readonly string[] NationalStadiums = ["Wembley", "Atatürk Oly", "Atatürk Oli", "Stade de France", "La Cartuja", "Olympiastadion Berlin"];

    /// <summary>
    /// Lig süper kupa mı ?
    /// </summary>
    /// <param name="leagueId">API-Football lig numarası.</param>
    /// <returns>Süper kupaysa true.</returns>
    public static bool IsSuperCup(int? leagueId) => leagueId is { } id && SuperCups.Contains(id);

    /// <summary>
    /// Maç tarafsız sahada mı ?
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="homeRecent">Ev sahibinin oynanmış maçları (kendi stadı ve şehri için).</param>
    /// <returns>Tarafsız sahaysa true; stat bilinmiyorsa yalnızca süper kupada true (Almanya hariç, orada şampiyonun sahasında oynanır).</returns>
    public static bool IsNeutral(MatchSummary match, IReadOnlyList<TeamRecentMatch> homeRecent)
    {
        var superCup = IsSuperCup(match.LeagueId);
        if (!superCup && !IsRound(match, "Final") && !IsRound(match, "Semi-finals"))
            return false;

        if (match.VenueName is not { Length: > 0 } venue)
            return superCup && match.LeagueId != GermanSuperCup;

        if (homeRecent.Any(m => m.IsHome == true && !IsSuperCup(m.LeagueId) && Same(m.VenueName, venue)))
            return false;

        return superCup
            || NationalStadiums.Any(s => CultureInfo.InvariantCulture.CompareInfo.IndexOf(venue, s, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)
            || (match.VenueCity is { } city && RecentForm.HomeCity(homeRecent) is { } home && !Same(city, home));
    }

    private static bool IsRound(MatchSummary match, string round) => string.Equals(match.Round, round, StringComparison.OrdinalIgnoreCase);

    private static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Compare(a, b, CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0;
}
