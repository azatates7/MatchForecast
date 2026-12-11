using MatchForecast.Models.Response;

namespace MatchForecast.Infrastructure.ApiFootball;

/*
 * Popüler ligler, ülke + lig adı çiftiyle ve öncelik sırasıyla. Yalnızca ad yetmez: API-Football'da "Premier League"
 * Ermenistan, Etiyopya, Ukrayna gibi pek çok ülkede, "Ligue 1" Cezayir'de, "Serie A" Brezilya'da da vardır.
 * Avrupa ve dünya kupalarının (milli takım turnuvaları dahil) ülkesi "World"dür. Rank küçük olan daha popülerdir; listede
 * olmayan lig popüler sayılmaz (null).
 * Süper Lig ve Türkiye Kupası gece analizinde ayrıca (tamamı) alındığı için listede en üstte durur; popüler
 * DailyForecast:PopularCount (20) kontenjanından düşülmez.
 * Sıralama: büyük turnuvalar ve UEFA ülke sıralamasındaki ilk 5 lig, sonra Avrupa kupaları ve diğer büyük ligler,
 * sonra ulusal kupalar ve Avrupa dışı büyük ligler.
 * Adlar API-Football'daki adlardır; emin olunmayanlar GET /leagues?country=... ile doğrulanmalıdır.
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

        // Milli takım büyük turnuvaları (dönemleri geldiğinde)
        ("World", "World Cup", 1),
        ("World", "Euro Championship", 1),

        ("World", "UEFA Champions League", 1),
        ("England", "Premier League", 2),
        ("Spain", "La Liga", 3),
        ("Italy", "Serie A", 4),
        ("Germany", "Bundesliga", 5),
        ("World", "UEFA Europa League", 6),
        ("France", "Ligue 1", 7),
        ("World", "UEFA Europa Conference League", 8),
        ("World", "UEFA Conference League", 8),
        ("World", "UEFA Nations League", 8),
        ("World", "UEFA Super Cup", 8),
        ("World", "FIFA Club World Cup", 8),
        ("Netherlands", "Eredivisie", 9),
        ("Portugal", "Primeira Liga", 10),
        ("Belgium", "Jupiler Pro League", 11),
        ("England", "Championship", 11),

        // Büyük ulusal kupalar
        ("England", "FA Cup", 12),
        ("Spain", "Copa del Rey", 12),
        ("Italy", "Coppa Italia", 12),
        ("Germany", "DFB Pokal", 12),
        ("France", "Coupe de France", 13),
        ("England", "League Cup", 13),
        ("Netherlands", "KNVB Beker", 14),
        ("Portugal", "Taça de Portugal", 14),

        // Avrupa dışı büyük ligler ve kupalar. Suudi Arabistan Pro League listede yok: yalnızca Al-Nassr'ın maçları istenir,
        // o da Popüler takımlar (popular_teams, Yönetim › Zamanlanmış işler) ile alınır.
        ("Brazil", "Serie A", 15),
        ("World", "CONMEBOL Libertadores", 15),
        ("Argentina", "Liga Profesional Argentina", 16),
        ("USA", "Major League Soccer", 16),
        ("Mexico", "Liga MX", 17),
        ("Brazil", "Copa Do Brasil", 17),
        ("Scotland", "Premiership", 17),

        ("Turkey", "1. Lig", 18),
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