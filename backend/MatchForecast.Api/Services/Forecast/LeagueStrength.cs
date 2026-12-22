namespace MatchForecast.Api.Services.Forecast;

/*
 * Farklı liglerden takımların Elo puanını karşılaştırmak için lig farkı (kupa ve Avrupa maçları; SeasonRatings).
 * - Elo her ligin kendi içinde hesaplanır (ortalama 1500); farklı liglerdeki 1500'ler aynı güç değildir.
 * - Üst lig değerleri 2025-26 ve 2026-27 UEFA maçlarından (308 maç) ölçüldü, Premier League = 0. Yılda bir gözden geçirmek yeterlidir.
 * - İkinci ligler, aynı ülkenin üst liginden SecondTierGap puan zayıf sayılır (Türkiye ve İngiltere kupa maçlarından ölçüldü).
 * - Listede olmayan ligde null: fark bilinmediği için kupa beklentisi hesaplanmaz.
 */
public static class LeagueStrength
{
    public const double SecondTierGap = 250;

    private static readonly Dictionary<int, double> TopLeagues = new()
    {
        [39] = 0, [140] = -120, [135] = -150, [78] = -100, [61] = -120, [94] = -140, [144] = -200, [203] = -240, [88] = -290
    };

    // İkinci lig numarası ve aynı ülkenin üst ligi.
    private static readonly Dictionary<int, int> SecondTiers = new()
    {
        [40] = 39, [141] = 140, [136] = 135, [79] = 78, [62] = 61, [204] = 203, [89] = 88
    };

    /// <summary>
    /// Ligin Elo farkı.
    /// </summary>
    /// <param name="leagueId">API-Football lig numarası.</param>
    /// <returns>Premier League'e göre fark; lig bilinmiyorsa null.</returns>
    public static double? Offset(int leagueId)
    {
        if (TopLeagues.TryGetValue(leagueId, out var top))
            return top;

        return SecondTiers.TryGetValue(leagueId, out var parent) ? TopLeagues[parent] - SecondTierGap : null;
    }
}
