using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * İki maçlı UEFA eşleşmesinin rövanşı (Şampiyonlar Ligi, Avrupa Ligi, Konferans Ligi; ön elemeden yarı finale kadar).
 * - İlk maçta geride kalan takım rövanşta daha çok gol atar: 90 dakikalık beklentisi Forecast:SecondLegWeight (0,15) kadar artar. Öndeki takımınki değişmez.
 * - İlk maç berabere bittiyse, finalde, lig aşamasında, ilk maçta ve diğer kupalarda etkisi yoktur.
 * - Ölçüm: 181 rövanşta geride kalan takım beklenenin 1,26 ± 0,08 katı gol attı, öndeki 1,02 katı. Örnek küçük olduğu için etkinin yaklaşık yarısı kullanılır.
 */
public static class SecondLeg
{
    /// <summary>
    /// Rövanşta takımların gol beklentisinin çarpanları.
    /// </summary>
    /// <param name="match">Maç.</param>
    /// <param name="firstLeg">Eşleşmenin ilk maçı, ev sahibinin gözünden (RecentForm.FirstLeg); yoksa null.</param>
    /// <param name="homeNext">Ev sahibinin sonraki maçları (rövanş burada görünürse bu maç ilk maçtır).</param>
    /// <param name="weight">Forecast:SecondLegWeight.</param>
    /// <returns>Ev sahibinin ve deplasman takımının çarpanı; etki yoksa ikisi de 1.</returns>
    public static (double Home, double Away) Factors(MatchSummary match, TeamRecentMatch? firstLeg, IReadOnlyList<TeamNextMatch> homeNext, double weight)
    {
        if (!Qualification.IsTwoLegged(match) || firstLeg is not { GoalsFor: { } scored, GoalsAgainst: { } conceded } || scored == conceded
            || Qualification.SecondLegAhead(match, homeNext))

            return (1, 1);

        var factor = 1 + Math.Clamp(weight, 0, 1);

        return scored < conceded ? (factor, 1) : (1, factor);
    }
}
