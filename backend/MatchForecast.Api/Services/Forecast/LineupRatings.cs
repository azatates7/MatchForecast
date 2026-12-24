using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/// <summary>
/// İlk 11 ve yedeklerdeki oyunculara sezon ortalama puanını (API-Football players) yazar.
/// </summary>
public static class LineupRatings
{
    /// <summary>
    /// Takımın kadrosundaki oyunculara ortalama puanlarını ekler.
    /// </summary>
    /// <param name="lineups">Kadrolar (iki takım); yoksa null.</param>
    /// <param name="team">Puanı yazılacak takım.</param>
    /// <param name="stats">Takımın oyuncularının sezon istatistiği.</param>
    /// <returns>Puanları dolu kadrolar; istatistiği ya da puanı olmayan oyuncu değişmez.</returns>
    public static IReadOnlyList<TeamLineup>? Apply(IReadOnlyList<TeamLineup>? lineups, string team, IReadOnlyList<PlayerSeasonStats> stats)
    {
        if (lineups is null || stats.Count == 0)
            return lineups;

        return lineups.Select(l => l.Team != team ? l : l with
        {
            Players = l.Players.Select(p => WithRating(p, stats)).ToList(),
            Substitutes = l.Substitutes?.Select(p => WithRating(p, stats)).ToList()
        }).ToList();
    }

    // Önce oyuncu numarası; numarası olmayan oyuncu tam adıyla eşlenir.
    private static LineupPlayer WithRating(LineupPlayer player, IReadOnlyList<PlayerSeasonStats> stats)
    {
        var own = player.PlayerId is { } id
            ? stats.FirstOrDefault(s => s.PlayerId == id)
            : stats.FirstOrDefault(s => string.Equals(s.Name, player.Name, StringComparison.OrdinalIgnoreCase));

        return own?.Rating is { } rating ? player with { Rating = Math.Round(rating, 2) } : player;
    }
}
