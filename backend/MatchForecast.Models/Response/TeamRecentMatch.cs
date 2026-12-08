namespace MatchForecast.Models.Response;

/*
 * Takımın oynanmış resmi maçı (API-Football fixtures?team=&last=), form hesabı için. Result takımın gözünden:
 * "W" galibiyet, "D" beraberlik, "L" mağlubiyet (uzatma / penaltıyla biten maçta kazanan sayılır).
 */
// FixtureId: maçın API-Football numarası (son maçın resmi 11'inden teknik direktör okunur); eski önbellek kayıtlarında 0.
public sealed record TeamRecentMatch(DateTimeOffset Kickoff, string Competition, string Result, int FixtureId = 0);