namespace MatchForecast.Models.Response;

/// <summary>
/// Takımın oynanmış resmi maçı (API-Football fixtures?team=&amp;last=); form hesabı ve yöneticiye gösterilen son maçlar listesi için.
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
public sealed record TeamRecentMatch(DateTimeOffset Kickoff, string Competition, string Result, int FixtureId = 0,
    string? Opponent = null, bool? IsHome = null, int? GoalsFor = null, int? GoalsAgainst = null);