using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Oyuncuların gol atma ihtimali: takımın gol beklentisi, oyunculara 90 dakikadaki golleri ve beklenen süreleriyle paylaştırılır.
 * - 90 dakikadaki gol, takım ortalamasına ShrinkMatches maç kadar yaklaştırılır (az oynayan oyuncunun tek golü büyük görünmesin).
 * - Süre: resmi 11 varsa ilk 11'deki 80, yedek 20 dakika; yoksa sezon ortalaması. Kesin eksik oynamaz, şüphelinin süresi yarıya iner.
 * Ölçüm: beş ligin 8.072 oyuncu maçında ilk 4 oyuncu için tahmin %22, gerçekleşen %23 (resmi 11 belliyken); 11 belli değilken hesap %10 yüksek kaldığı için UnknownLineupFactor ile düşürülür.
 */
public static class ScorerChances
{
    public const int Count = 4;

    private const int MinTeamGoals = 5;
    private const int MinKnownPlayers = 9;
    private const double ShrinkMatches = 6;
    private const double StarterMinutes = 80;
    private const double SubstituteMinutes = 20;
    private const double UnknownLineupFactor = 0.9;
    // Gollerin kalanı rakibin kendi kalesine attığı goldür.
    private const double OwnGoalFree = 0.97;

    /// <summary>
    /// İki takımın gol atma ihtimali en yüksek oyuncuları.
    /// </summary>
    /// <param name="home">Ev sahibi.</param>
    /// <param name="away">Deplasman takımı.</param>
    /// <param name="absences">Eksik oyuncular (iki takım).</param>
    /// <returns>En çok 4 oyuncu, ihtimale göre azalan; veri yoksa boş.</returns>
    public static IReadOnlyList<ScorerChance> Top(InsightSide home, InsightSide away, IReadOnlyList<TeamAbsence> absences) =>
        Of(home, absences).Concat(Of(away, absences)).OrderByDescending(x => x.Exact).ThenByDescending(x => x.Chance.Goals)
            .Take(Count).Select(x => x.Chance).ToList();

    private static List<(ScorerChance Chance, double Exact)> Of(InsightSide side, IReadOnlyList<TeamAbsence> absences)
    {
        var goals = side.Players.Sum(p => p.Goals);
        var played = side.Players.Sum(p => p.Minutes) / 90.0;
        if (goals < MinTeamGoals || played <= 0)
            return [];

        var average = goals / played;
        var matches = Math.Max(1, side.Players.Max(p => p.Appearances));
        var starters = Starters(side.Lineup);
        var weights = side.Players.Select(p =>
        {
            var status = side.StatusOf(p, absences);
            var minutes = starters is not null ? OfficialMinutes(p, side.Lineup!, starters)
                : status is null ? Math.Min(90, p.Minutes / (double)matches)
                : status == TeamAbsence.Doubtful ? Math.Min(90, p.Minutes / (double)matches) / 2
                : 0;

            return (Player: p, Doubtful: starters is null && status == TeamAbsence.Doubtful,
                Weight: (p.Goals + ShrinkMatches * average) / (p.Minutes / 90.0 + ShrinkMatches) * minutes);
        }).ToList();
        var total = weights.Sum(x => x.Weight);
        if (total <= 0)
            return [];

        var scale = side.Goals * OwnGoalFree * (starters is null ? UnknownLineupFactor : 1) / total;

        return weights.Where(x => x.Weight > 0 && x.Player.Goals > 0).Select(x =>
        {
            var chance = 1 - Math.Exp(-scale * x.Weight);

            return (new ScorerChance(side.Team, x.Player.PlayerId, x.Player.Name, x.Player.Goals, x.Player.Appearances, PoissonMath.ToPercent(chance), x.Doubtful), chance);
        }).ToList();
    }

    // Yedekler bilinmiyorsa 11'de olmayan oyuncu yedek sayılır.
    private static double OfficialMinutes(PlayerSeasonStats player, TeamLineup lineup, HashSet<int> starters) =>
        starters.Contains(player.PlayerId) ? StarterMinutes
        : lineup.Substitutes is null || lineup.Substitutes.Any(s => s.PlayerId == player.PlayerId) ? SubstituteMinutes
        : 0;

    /// <summary>
    /// Resmi 11'in numarası bilinen oyuncuları.
    /// </summary>
    /// <param name="lineup">Takımın 11'i.</param>
    /// <returns>Oyuncu numaraları; 11 resmi değilse ya da en az 9 oyuncusu bilinmiyorsa null.</returns>
    public static HashSet<int>? Starters(TeamLineup? lineup)
    {
        if (lineup is not { Kind: TeamLineup.Official })
            return null;

        var ids = lineup.Players.Select(p => p.PlayerId).OfType<int>().ToHashSet();

        return ids.Count >= MinKnownPlayers ? ids : null;
    }
}
