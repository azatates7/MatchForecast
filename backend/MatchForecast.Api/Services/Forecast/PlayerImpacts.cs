using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * "Oynarsa / oynamazsa": her takımdan bir oyuncunun yokluğunda 1 / X / 2 olasılıkları.
 * - Oyuncu: oynaması şüpheli olanlardan gol ve asist payı en yüksek olan; şüpheli yoksa takımın payı en yüksek oyuncusu. Kesin eksikler ve resmi 11'de olmayanlar seçilmez.
 * - Etki, tahminde kullanılan ölçülmüş katsayıyla aynıdır: oyuncu yoksa takımın gol beklentisi payı × Forecast:AbsenceWeight kadar düşer (AbsenceImpact.GoalFactor).
 */
public static class PlayerImpacts
{
    private const int MinContributions = 5;
    private const double MinShare = 0.08;

    /// <summary>
    /// İki takımın birer oyuncusu için olasılıklar.
    /// </summary>
    /// <param name="home">Ev sahibi.</param>
    /// <param name="away">Deplasman takımı.</param>
    /// <param name="absences">Eksik oyuncular (iki takım).</param>
    /// <param name="weight">Forecast:AbsenceWeight.</param>
    /// <param name="rho">Skor tablosu düzeltmesi.</param>
    /// <returns>Takım başına en çok bir satır; payı belirgin oyuncusu olmayan takım yer almaz.</returns>
    public static IReadOnlyList<PlayerImpact> Of(InsightSide home, InsightSide away, IReadOnlyList<TeamAbsence> absences, double weight, double rho)
    {
        var with = Percents(home.Goals, away.Goals, rho);
        var result = new List<PlayerImpact>();
        foreach (var side in new[] { home, away })
        {
            if (Candidate(side, absences) is not { } pick)
                continue;

            var factor = 1 - Math.Clamp(weight, 0, 1) * pick.Share;
            var without = ReferenceEquals(side, home) ? Percents(home.Goals * factor, away.Goals, rho) : Percents(home.Goals, away.Goals * factor, rho);
            result.Add(new PlayerImpact(side.Team, pick.Player.PlayerId, pick.Player.Name, PoissonMath.ToPercent(pick.Share), pick.Doubtful, with, without));
        }

        return result;
    }

    private static (PlayerSeasonStats Player, double Share, bool Doubtful)? Candidate(InsightSide side, IReadOnlyList<TeamAbsence> absences)
    {
        var total = side.Players.Sum(p => p.Goals + p.Assists);
        if (total < MinContributions)
            return null;

        var starters = ScorerChances.Starters(side.Lineup);
        var candidates = side.Players
            .Select(p => (Player: p, Share: (p.Goals + p.Assists) / (double)total, Status: side.StatusOf(p, absences)))
            .Where(x => x.Share >= MinShare && (starters is not null ? starters.Contains(x.Player.PlayerId) : x.Status is null or TeamAbsence.Doubtful))
            .Select(x => (x.Player, x.Share, Doubtful: starters is null && x.Status == TeamAbsence.Doubtful))
            .OrderByDescending(x => x.Doubtful).ThenByDescending(x => x.Share).ThenByDescending(x => x.Player.Minutes)
            .ToList();

        return candidates.Count > 0 ? candidates[0] : null;
    }

    /// <summary>
    /// Gol beklentilerinden 1 / X / 2 yüzdeleri.
    /// </summary>
    /// <param name="home">Ev sahibinin gol beklentisi.</param>
    /// <param name="away">Deplasman takımının gol beklentisi.</param>
    /// <param name="rho">Skor tablosu düzeltmesi.</param>
    /// <returns>Toplamı 100 olan yüzdeler.</returns>
    public static OutcomePercents Percents(double home, double away, double rho)
    {
        var (h, d, a) = PoissonMath.ToPercents(new ScoreMatrix(home, away, Math.Clamp(rho, -0.2, 0)).Outcome());

        return new OutcomePercents(h, d, a);
    }
}
