namespace MatchForecast.Api.Services.Forecast;

/*
 * Farklı liglerden takımların Elo puanını karşılaştırmak için lig farkı (kupa ve Avrupa maçları; SeasonRatings).
 * - Elo her ligin kendi içinde hesaplanır (ortalama 1500); farklı liglerdeki 1500'ler aynı güç değildir.
 * - Üst lig değerleri 2025-26 ve 2026-27 UEFA maçlarından ölçüldü (936 maç), Premier League = 0. Yılda bir gözden geçirmek yeterlidir.
 * - Alt ligler kendi ülkesinin üst liginden LowerLeagues'taki puan kadar zayıf sayılır (aynı iki sezonun ulusal kupalarındaki 531 maç). Örneği az olan liglerde değer ortalamaya çekildi.
 * - Listede olmayan ligde null: fark bilinmediği için kupa beklentisi hesaplanmaz.
 */
public static class LeagueStrength
{
    private static readonly Dictionary<int, double> TopLeagues = new()
    {
        [39] = 0, [140] = -120, [135] = -150, [78] = -100, [61] = -120, [94] = -140, [144] = -200, [203] = -240, [88] = -290,
        // Danimarka, Macaristan, Yunanistan, Polonya, Norveç, Çekya, Avusturya, İsviçre, Hırvatistan
        [119] = -190, [271] = -230, [197] = -250, [106] = -250, [103] = -270, [345] = -290, [218] = -330, [207] = -330, [210] = -350,
        // Kıbrıs, Azerbaycan, Sırbistan, Ukrayna, İskoçya, İsveç, Romanya, Bulgaristan, İsrail
        [318] = -350, [419] = -350, [286] = -370, [333] = -370, [179] = -390, [113] = -390, [283] = -390, [172] = -410, [383] = -430
    };

    // Alt lig numarası => aynı ülkenin üst ligi ve ondan farkı.
    private static readonly Dictionary<int, (int Top, double Gap)> LowerLeagues = new()
    {
        // Türkiye: 1. Lig, 2. Lig, 3. Lig (dört grup)
        [204] = (203, 275), [205] = (203, 350), [552] = (203, 400), [553] = (203, 400), [554] = (203, 400), [1027] = (203, 400),
        // İngiltere: Championship, League One, League Two, National League
        [40] = (39, 225), [41] = (39, 275), [42] = (39, 325), [43] = (39, 500),
        // İspanya, İtalya, Almanya, Fransa, Hollanda
        [141] = (140, 150), [435] = (140, 200), [436] = (140, 200),
        [136] = (135, 125), [138] = (135, 300), [942] = (135, 300), [943] = (135, 300),
        [79] = (78, 125), [80] = (78, 300),
        [62] = (61, 125), [63] = (61, 225),
        [89] = (88, 200)
    };

    /// <summary>
    /// Lig, listedeki üst liglerden biri mi ?
    /// </summary>
    /// <param name="leagueId">API-Football lig numarası.</param>
    /// <returns>Üst ligse true.</returns>
    public static bool IsTop(int leagueId) => TopLeagues.ContainsKey(leagueId);

    /// <summary>
    /// Ligin Elo farkı.
    /// </summary>
    /// <param name="leagueId">API-Football lig numarası.</param>
    /// <returns>Premier League'e göre fark; lig bilinmiyorsa null.</returns>
    public static double? Offset(int leagueId)
    {
        if (TopLeagues.TryGetValue(leagueId, out var top))
            return top;

        return LowerLeagues.TryGetValue(leagueId, out var lower) ? TopLeagues[lower.Top] - lower.Gap : null;
    }
}
