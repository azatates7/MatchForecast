using MatchForecast.Infrastructure.ApiFootball;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Kupada turu geçme olasılığı (OutcomeProbabilities.QualifyHome / QualifyAway).
 * - 90 dakika: tahminin skor tablosu; rövanşta ilk maçın averajı eklenir.
 * - Eşitlikte 30 dakika uzatma (gol beklentisinin üçte biri), o da eşitse penaltılar yarı yarıya: ölçülen 229 seride ev sahibi 115, deplasman 114 kez kazandı.
 * - Yalnızca turu belirleyen maçta hesaplanır; iki ayaklı eşleşmenin ilk maçında ve lig / grup maçında null.
 */
public static class Qualification
{
    private const double ExtraTimeShare = 1 / 3.0;

    // UEFA turnuvaları: final dışındaki eleme turları iki maçlıdır.
    private static readonly HashSet<int> TwoLegged = [2, 3, 848];

    // Yalnızca yarı finali iki maçlı kupalar: Copa del Rey, Coppa Italia, İngiltere Lig Kupası.
    private static readonly HashSet<int> TwoLeggedSemiFinals = [143, 137, 48];

    // Turu tek maçta belirlenen kupalar: Türkiye, FA Cup, DFB Pokal, Fransa Kupası.
    private static readonly HashSet<int> SingleMatch = [206, 45, 81, 66];

    private static readonly TimeSpan SameMatch = TimeSpan.FromMinutes(30);

    /// <summary>
    /// İki maçlı UEFA eşleşmesi mi ? Final tek maçtır.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <returns>Şampiyonlar Ligi, Avrupa Ligi ya da Konferans Ligi'nde final dışındaki eleme turuysa true.</returns>
    public static bool IsTwoLegged(MatchSummary match) =>
        match.LeagueId is { } league && TwoLegged.Contains(league) && RecentForm.IsKnockout(match.Round) && !IsFinal(match);

    /// <summary>
    /// Eşleşmenin rövanşı daha oynanacak mı (bu maç ilk maç mı) ?
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="homeNext">Ev sahibinin sonraki maçları; bu maçın kendisi listede olabilir, sayılmaz.</param>
    /// <returns>Aynı rakiple aynı turnuvada daha sonra bir maç varsa true.</returns>
    public static bool SecondLegAhead(MatchSummary match, IReadOnlyList<TeamNextMatch> homeNext) =>
        homeNext.Any(m => m.Kickoff > match.Kickoff + SameMatch && string.Equals(m.Opponent, match.AwayTeam, StringComparison.OrdinalIgnoreCase)
            && string.Equals(m.Competition, match.League, StringComparison.OrdinalIgnoreCase));

    private static bool IsFinal(MatchSummary match) => string.Equals(match.Round, "Final", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Maç turu belirliyor mu ?
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="firstLeg">Eşleşmenin ilk maçı (RecentForm.FirstLeg); yoksa null.</param>
    /// <param name="homeNext">Ev sahibinin sonraki maçları (rövanş burada görünürse bu maç ilk maçtır).</param>
    /// <returns>Tur bu maçta belli olacaksa true.</returns>
    public static bool Decides(MatchSummary match, TeamRecentMatch? firstLeg, IReadOnlyList<TeamNextMatch> homeNext)
    {
        var cupRound = RecentForm.IsKnockout(match.Round) && ApiFootballOddsProvider.IsLeagueRound(match.Round) == false;
        if (!cupRound || match.Round!.Contains("3rd Place", StringComparison.OrdinalIgnoreCase))
            return false;

        if (SecondLegAhead(match, homeNext))
            return false;

        if (firstLeg is { GoalsFor: not null, GoalsAgainst: not null })
            return true;

        var (final, semiFinal) = (IsFinal(match), match.Round.Equals("Semi-finals", StringComparison.OrdinalIgnoreCase));

        return match.LeagueId is { } league
            && (VenueEffect.IsSuperCup(league) || SingleMatch.Contains(league) || (TwoLegged.Contains(league) && final) || (TwoLeggedSemiFinals.Contains(league) && !semiFinal));
    }

    /// <summary>
    /// Ev sahibinin turu geçme olasılığı.
    /// </summary>
    /// <param name="home">Ev sahibinin 90 dakikalık gol beklentisi.</param>
    /// <param name="away">Deplasman takımının 90 dakikalık gol beklentisi.</param>
    /// <param name="rho">Skor tablosu düzeltmesi.</param>
    /// <param name="lead">Ev sahibinin ilk maçtaki averajı (gerideyse eksi); tek maçta 0.</param>
    /// <returns>0 ile 1 arası olasılık.</returns>
    public static double Home(double home, double away, double rho, int lead = 0)
    {
        double wins = 0, level = 0;
        foreach (var (h, a, p) in new ScoreMatrix(home, away, Math.Clamp(rho, -0.2, 0)).Cells())
        {
            if (h - a + lead > 0)
                wins += p;
            else if (h - a + lead == 0)
                level += p;
        }

        var (extraHome, extraDraw, _) = new ScoreMatrix(home * ExtraTimeShare, away * ExtraTimeShare).Outcome();

        return wins + level * (extraHome + extraDraw / 2);
    }

    /// <summary>
    /// Olasılıklara turu geçme yüzdelerini ekler.
    /// </summary>
    /// <param name="outcomes">Maçın olasılıkları.</param>
    /// <param name="home">Ev sahibinin turu geçme olasılığı.</param>
    /// <returns>Yüzdeler 1 ile 99 arasında, toplamı 100.</returns>
    public static OutcomeProbabilities Apply(OutcomeProbabilities outcomes, double home)
    {
        var percent = Math.Clamp(PoissonMath.ToPercent(home), 1, 99);

        return outcomes with { QualifyHome = percent, QualifyAway = 100 - percent };
    }
}
