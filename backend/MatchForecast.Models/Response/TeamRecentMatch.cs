namespace MatchForecast.Models.Response;

/// <summary>
/// Takımın oynanmış resmi maçı (API-Football fixtures?team=&amp;last=); form hesabı ve "Son 5 maç" tablosu için.
/// </summary>
/// <param name="Kickoff">Maçın başlama zamanı.</param>
/// <param name="Competition">Turnuva adı.</param>
/// <param name="Result">
/// Takımın gözünden sonuç: "W" galibiyet, "D" beraberlik, "L" mağlubiyet.
/// Uzatma ya da penaltıyla biten maçta kazanan sayılır.
/// </param>
/// <param name="FixtureId">Maçın API-Football numarası (son maçın resmi 11'inden teknik direktör okunur); eski önbellek kayıtlarında 0.</param>
/// <param name="Opponent">Rakip takımın adı; eski önbellek kayıtlarında null.</param>
/// <param name="IsHome">Takım ev sahibiyse true; eski önbellek kayıtlarında null.</param>
/// <param name="GoalsFor">Takımın attığı gol (uzatma dahil); bilinmiyorsa null.</param>
/// <param name="GoalsAgainst">Takımın yediği gol (uzatma dahil); bilinmiyorsa null.</param>
/// <param name="VenueCity">Maçın oynandığı şehir (fixture.venue.city); bilinmiyorsa null.</param>
/// <param name="Travel">
/// Yalnızca "Son 5 maç" tablosunda (recent-form) doldurulur: "home" iç saha, "bus" aynı ya da yakın şehirde deplasman, "plane" uzak deplasman.
/// Mesafe bilinmiyorsa null.
/// </param>
/// <param name="IsLeague">Ulusal lig maçıysa true, kupa / Avrupa / milli maçsa false; tur bilinmiyorsa null.</param>
/// <param name="LeagueId">Turnuvanın API-Football numarası; bilinmiyorsa null.</param>
/// <param name="Season">Turnuvanın sezonu; bilinmiyorsa null.</param>
/// <param name="VenueName">Maçın oynandığı stat (fixture.venue.name; tarafsız saha tespiti için); bilinmiyorsa null.</param>
public sealed record TeamRecentMatch(DateTimeOffset Kickoff, string Competition, string Result, int FixtureId = 0,
    string? Opponent = null, bool? IsHome = null, int? GoalsFor = null, int? GoalsAgainst = null, string? VenueCity = null,
    string? Travel = null, bool? IsLeague = null, int? LeagueId = null, int? Season = null, string? VenueName = null)
{
    public const string Home = "home";
    public const string Bus = "bus";
    public const string Plane = "plane";
}