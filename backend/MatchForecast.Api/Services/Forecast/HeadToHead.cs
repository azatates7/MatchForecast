using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * İki takımın aradaki maçları.
 * - Factor: aynı ligdeki son 5 karşılaşmanın averajı, maç + 2'ye bölünür ve en fazla ±2 sayılır; Forecast:HeadToHeadWeight (0,04) ile üstel çarpan olur.
 *   Ev sahibinin beklentisi çarpılır, deplasmanınki bölünür: sürekli 2 farkla kazanan takım yaklaşık %6 kazanır.
 * - Ölçüm: beş ligde 1.935 maç; 0,04 ağırlık 1 / X / 2 sapmasını 2025-26'da 0,9951'den 0,9941'e, 2026-27'de 0,9657'den 0,9624'e indirdi.
 */
public static class HeadToHead
{
    public const int Count = 5;

    private const double MaxDifference = 2;
    private static readonly TimeSpan SameMatch = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Ev sahibinin gol beklentisinin çarpanı; deplasman takımınınki buna bölünür.
    /// </summary>
    /// <param name="meetings">Aradaki maçlar, ev sahibinin gözünden.</param>
    /// <param name="match">Bu maç.</param>
    /// <param name="weight">Forecast:HeadToHeadWeight.</param>
    /// <returns>Çarpan; aynı ligde önceki maç yoksa 1.</returns>
    public static double Factor(IReadOnlyList<TeamRecentMatch> meetings, MatchSummary match, double weight)
    {
        var differences = Before(meetings, match)
            .Where(m => m.IsLeague == true && m.LeagueId == match.LeagueId && m is { GoalsFor: not null, GoalsAgainst: not null })
            .Take(Count).Select(m => m.GoalsFor!.Value - m.GoalsAgainst!.Value).ToList();

        return differences.Count == 0
            ? 1
            : Math.Exp(Math.Clamp(weight, 0, 1) * Math.Clamp(differences.Sum() / (differences.Count + 2.0), -MaxDifference, MaxDifference));
    }

    /// <summary>
    /// Bu maçtan önceki karşılaşmalar, en yeni önce.
    /// </summary>
    /// <param name="meetings">Aradaki maçlar.</param>
    /// <param name="match">Bu maç.</param>
    /// <returns>Maçlar; yoksa boş.</returns>
    public static IEnumerable<TeamRecentMatch> Before(IReadOnlyList<TeamRecentMatch> meetings, MatchSummary match) =>
        meetings.Where(m => m.Kickoff < match.Kickoff - SameMatch).OrderByDescending(m => m.Kickoff);
}
