namespace MatchForecast.Models.Response;

/// <summary>
/// İki takımın maç öncesi son maçları (API-Football); herkese açık "Son 5 maç" tablosu (GET /api/matches/{id}/recent-form).
/// </summary>
/// <param name="Home">Ev sahibi takımın son maçları.</param>
/// <param name="Away">Deplasman takımının son maçları.</param>
public sealed record MatchRecentForm(TeamRecentForm Home, TeamRecentForm Away);

/// <summary>
/// Bir takımın bu maçtan önce oynadığı son 5 resmi maç, en yeni önce.
/// </summary>
/// <param name="Team">Takımın fikstürdeki adı.</param>
/// <param name="Last">Son 5 resmi maç (iç saha ve deplasman birlikte).</param>
public sealed record TeamRecentForm(string Team, IReadOnlyList<TeamRecentMatch> Last);