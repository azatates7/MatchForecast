using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.ApiFootball;

/*
 * Popüler ligler, ülke + lig adı çiftiyle ve öncelik sırasıyla. Yalnızca ad yetmez: API-Football'da "Premier League"
 * Ermenistan, Etiyopya, Ukrayna gibi pek çok ülkede, "Ligue 1" Cezayir'de, "Serie A" Brezilya'da da vardır.
 * Avrupa kupalarının ülkesi "World"dür. Rank küçük olan daha popülerdir; listede olmayan lig popüler sayılmaz (null).
 * Süper Lig gece analizinde ayrıca (tamamı) alındığı için listede en üstte durur; popüler 10 kontenjanından düşülür.
 */
public static class PopularLeagues
{
    private static readonly (string Country, string League, int Rank)[] Ranked =
    [
        ("Turkey", "Süper Lig", 0),
        ("Turkey", "Super Lig", 0),
        // Türkiye Kupası: API-Football'daki adı kesin değil; olası adların hepsi (ülke Turkey ile birlikte).
        ("Turkey", "Türkiye Kupası", 0),
        ("Turkey", "Turkiye Kupasi", 0),
        ("Turkey", "Turkish Cup", 0),
        ("Turkey", "Cup", 0),
        ("World", "UEFA Champions League", 1),
        ("England", "Premier League", 2),
        ("Spain", "La Liga", 3),
        ("Italy", "Serie A", 4),
        ("Germany", "Bundesliga", 5),
        ("World", "UEFA Europa League", 6),
        ("France", "Ligue 1", 7),
        ("World", "UEFA Europa Conference League", 8),
        ("World", "UEFA Conference League", 8),
        ("Netherlands", "Eredivisie", 9),
        ("Portugal", "Primeira Liga", 10),
        ("England", "Championship", 11),
    ];

    // Gece işinde Süper Lig gibi her maçı alınan yerli kupa (sayı sınırına girmez).
    public static bool IsTurkishCup(MatchSummary match) =>
        string.Equals(match.Country, "Turkey", StringComparison.OrdinalIgnoreCase)
        && match.League is { } league
        && (league.Equals("Türkiye Kupası", StringComparison.OrdinalIgnoreCase) || league.Equals("Turkiye Kupasi", StringComparison.OrdinalIgnoreCase)
            || league.Equals("Turkish Cup", StringComparison.OrdinalIgnoreCase) || league.Equals("Cup", StringComparison.OrdinalIgnoreCase));

    public static int? Rank(MatchSummary match)
    {
        foreach (var (country, league, rank) in Ranked)
        {
            if (string.Equals(match.Country, country, StringComparison.OrdinalIgnoreCase)
                && string.Equals(match.League, league, StringComparison.OrdinalIgnoreCase))
                return rank;
        }
        return null;
    }
}