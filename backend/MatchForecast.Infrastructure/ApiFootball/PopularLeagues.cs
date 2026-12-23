using MatchForecast.Models.Response;

namespace MatchForecast.Infrastructure.ApiFootball;

/*
 * Popüler ligler, ülke + lig adı çiftiyle ve öncelik sırasıyla. Yalnızca ad yetmez: API-Football'da "Premier League" Ermenistan, Etiyopya, Ukrayna gibi pek çok ülkede, "Ligue 1" Cezayir'de, "Serie A" Brezilya'da da vardır.
 * Avrupa ve dünya kupalarının (milli takım turnuvaları dahil) ülkesi "World"dür. Rank küçük olan daha popülerdir; listede olmayan lig popüler sayılmaz (null).
 * Süper Lig ve Türkiye Kupası gece analizinde ayrıca (tamamı) alındığı için listede en üstte durur; popüler DailyForecast:PopularCount (20) kontenjanından düşülmez.
 * Sıralama: Türkiye, Hollanda, FIFA A milli takım turnuvaları, UEFA A milli takım organizasyonları, sonra Şampiyonlar Ligi ve UEFA ülke sıralamasındaki ilk 5 lig, Avrupa kupaları ve diğer büyük ligler, ulusal kupalar ve Avrupa dışı büyük ligler.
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

        // Hollanda: Türkiye'den hemen sonra (lig ve kupa).
        ("Netherlands", "Eredivisie", 1),
        ("Netherlands", "KNVB Beker", 1),

        // FIFA A milli takım turnuvaları (dönemleri geldiğinde), sonra UEFA A milli takım organizasyonları.
        ("World", "World Cup", 2),
        ("World", "World Cup - Qualification Europe", 2),
        ("World", "World Cup - Qualification Intercontinental Play-offs", 2),
        ("World", "Euro Championship", 3),
        ("World", "Euro Championship - Qualification", 3),
        ("World", "UEFA Nations League", 3),

        ("World", "UEFA Champions League", 4),
        ("World", "UEFA Europa League", 9),
        ("World", "UEFA Europa Conference League", 11),
        ("World", "UEFA Conference League", 11),
        ("World", "UEFA Super Cup", 11),
        ("World", "FIFA Club World Cup", 11),
        ("England", "Premier League", 5),
        ("Spain", "La Liga", 6),
        ("Italy", "Serie A", 7),
        ("Germany", "Bundesliga", 8),
        ("France", "Ligue 1", 10),
        ("Portugal", "Primeira Liga", 13),
        ("England", "Championship", 14),

        // Büyük ulusal kupalar
        ("England", "FA Cup", 15),
        ("Spain", "Copa del Rey", 15),
        ("Italy", "Coppa Italia", 15),
        ("Italy", "Super Cup", 15),
        ("Germany", "DFB Pokal", 15),
        ("France", "Coupe de France", 16),
        ("England", "League Cup", 16),
        ("England", "EFL Trophy", 17),
        ("Portugal", "Taça de Portugal", 17),

        // Avrupa dışı büyük ligler ve kupalar. Suudi Arabistan Pro League listede yok: yalnızca Al-Nassr'ın maçları istenir, o da Popüler takımlar (popular_teams, Yönetim › Zamanlanmış işler) ile alınır.
        ("Brazil", "Serie A", 18),
        ("World", "CONMEBOL Libertadores", 18),
        ("Argentina", "Liga Profesional Argentina", 19),
        ("USA", "Major League Soccer", 19),
        ("Mexico", "Liga MX", 20),
        ("Brazil", "Copa Do Brasil", 20),

        ("Turkey", "1. Lig", 21),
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