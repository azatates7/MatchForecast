namespace MatchForecast.Models.Response;

/*
 * Maçın liginin puan durumu (API-Football /standings). Grup / konferans varsa maçın takımlarının bulunduğu grup,
 * bulunamazsa ilk grup. Lig usulü olmayan turnuvada (kupa, eleme) yoktur.
 */
/// <param name="Form">Son maçlar, en eskiden en yeniye ("WWDLW"); yoksa null.</param>
/// <param name="Description">Bölge açıklaması (ör. "Promotion - Champions League"); yoksa null.</param>
public sealed record StandingRow(
    int Rank,
    int? TeamId,
    string Team,
    string? Logo,
    int Played,
    int Win,
    int Draw,
    int Lose,
    int GoalsFor,
    int GoalsAgainst,
    int GoalsDiff,
    int Points,
    string? Form,
    string? Description);

public sealed record LeagueStandings(string League, string? Group, IReadOnlyList<StandingRow> Rows);