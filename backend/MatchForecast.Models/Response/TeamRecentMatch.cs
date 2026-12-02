namespace MatchForecast.Models.Response;

/*
 * Takımın oynanmış resmi maçı (API-Football fixtures?team=&last=), form hesabı için. Result takımın gözünden:
 * "W" galibiyet, "D" beraberlik, "L" mağlubiyet (uzatma / penaltıyla biten maçta kazanan sayılır).
 */
public sealed record TeamRecentMatch(DateTimeOffset Kickoff, string Competition, string Result);