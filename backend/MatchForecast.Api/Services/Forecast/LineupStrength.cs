using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Resmi 11'in gücü, oyuncuların sezon istatistiğinden (API-Football players).
 * - Factor: sahadaki 11'in gol + asist payı, takımın alışılmış 11'inin payıyla (oyuncunun payı × ilk 11'de başlama oranı) karşılaştırılır; fark × Forecast:LineupWeight kadar gol beklentisi değişir.
 *   Resmi 11 açıklandıysa eksik oyuncu payının (AbsenceImpact.GoalFactor) yerine geçer: eksik oyuncu da 11'de olmadığı için iki kez sayılmaz.
 * - KeeperRested: 11'deki kaleci takımın düzenli kalecisi değilse true.
 * Ölçüm: beş ligde 4.058 takım maçı. 11'in payı alışılmıştan %10'dan fazla yüksekse takım beklenenin 1,10 katı, düşükse 0,97 katı gol attı.
 */
public static class LineupStrength
{
    private const int MinMatches = 5;
    private const int MinContributions = 5;
    private const int MinKnownPlayers = 9;
    // Maçların bu kadarından azında başlayan kaleci düzenli kaleci sayılmaz.
    private const double RegularKeeperShare = 0.4;

    /// <summary>
    /// Takımın gol beklentisinin çarpanı.
    /// </summary>
    /// <param name="lineup">Takımın 11'i; yalnızca resmi 11 kullanılır.</param>
    /// <param name="stats">Takımın oyuncularının sezon istatistiği.</param>
    /// <param name="weight">Forecast:LineupWeight.</param>
    /// <returns>Çarpan; 11 resmi değilse ya da istatistik yetersizse null.</returns>
    public static double? Factor(TeamLineup? lineup, IReadOnlyList<PlayerSeasonStats> stats, double weight)
    {
        if (Starters(lineup, stats) is not { } starters)
            return null;

        var total = stats.Sum(s => s.Goals + s.Assists);
        if (total < MinContributions)
            return null;

        var matches = stats.Max(s => s.Appearances);
        var usual = stats.Sum(s => (s.Goals + s.Assists) * Math.Min(1, s.Starts / (double)matches));
        var today = stats.Where(s => starters.Contains(s.PlayerId)).Sum(s => s.Goals + s.Assists);

        return 1 + Math.Clamp(weight, 0, 1) * (today - usual) / total;
    }

    /// <summary>
    /// Resmi 11'de düzenli kaleci yerine yedeği mi var ?
    /// </summary>
    /// <param name="lineup">Takımın 11'i; yalnızca resmi 11 kullanılır.</param>
    /// <param name="stats">Takımın oyuncularının sezon istatistiği.</param>
    /// <returns>Yedek kaleci oynuyorsa true; ölçülemiyorsa null.</returns>
    public static bool? KeeperRested(TeamLineup? lineup, IReadOnlyList<PlayerSeasonStats> stats)
    {
        if (Starters(lineup, stats) is null || (lineup!.Players.FirstOrDefault(p => p.Position == SquadPlayer.Goalkeeper) ?? lineup.Players.FirstOrDefault())?.PlayerId is not { } keeper)
            return null;

        var starts = stats.FirstOrDefault(s => s.PlayerId == keeper)?.Starts ?? 0;

        return starts < stats.Max(s => s.Appearances) * RegularKeeperShare;
    }

    // Resmi 11'in numarası bilinen oyuncuları; 11 resmi değilse ya da veri azsa null.
    private static HashSet<int>? Starters(TeamLineup? lineup, IReadOnlyList<PlayerSeasonStats> stats)
    {
        if (lineup is not { Kind: TeamLineup.Official } || stats.Count == 0 || stats.Max(s => s.Appearances) < MinMatches)
            return null;

        var ids = lineup.Players.Select(p => p.PlayerId).OfType<int>().ToHashSet();

        return ids.Count >= MinKnownPlayers ? ids : null;
    }
}
