package com.matchforecast.backendv2.jobs;

import java.util.List;

import com.matchforecast.backendv2.models.common.match.MatchSummary;

/**
 * Popüler ligler, ülke + lig adı çiftiyle ve öncelik sırasıyla; v1'deki PopularLeagues ile aynı liste (lig eklenip çıkarılırsa iki yerde de güncellenmeli).
 * Yalnızca ad yetmez: API-Football'da "Premier League" Ermenistan, Etiyopya, Ukrayna gibi pek çok ülkede, "Ligue 1" Cezayir'de, "Serie A" Brezilya'da da vardır.
 * Avrupa ve dünya kupalarının (milli takım turnuvaları dahil) ülkesi "World"dür. Rank küçük olan daha popülerdir; listede olmayan lig popüler sayılmaz (null).
 */
public final class PopularLeagues {

    private record Entry(String country, String league, int rank) {
    }

    private static final List<Entry> RANKED = List.of(
        new Entry("Turkey", "Süper Lig", 0),
        new Entry("Turkey", "Super Lig", 0),
        // Türkiye Kupası: API-Football'daki adı kesin değil; olası adların hepsi (ülke Turkey ile birlikte).
        new Entry("Turkey", "Türkiye Kupası", 0),
        new Entry("Turkey", "Turkiye Kupasi", 0),
        new Entry("Turkey", "Turkish Cup", 0),
        new Entry("Turkey", "Cup", 0),
        // Hollanda: Türkiye'den hemen sonra (lig ve kupa).
        new Entry("Netherlands", "Eredivisie", 1),
        new Entry("Netherlands", "KNVB Beker", 1),
        // FIFA A milli takım turnuvaları (dönemleri geldiğinde), sonra UEFA A milli takım organizasyonları.
        new Entry("World", "World Cup", 2),
        new Entry("World", "World Cup - Qualification Europe", 2),
        new Entry("World", "World Cup - Qualification Intercontinental Play-offs", 2),
        new Entry("World", "Euro Championship", 3),
        new Entry("World", "Euro Championship - Qualification", 3),
        new Entry("World", "UEFA Nations League", 3),
        new Entry("World", "UEFA Champions League", 4),
        new Entry("England", "Premier League", 5),
        new Entry("Spain", "La Liga", 6),
        new Entry("Italy", "Serie A", 7),
        new Entry("Germany", "Bundesliga", 8),
        new Entry("World", "UEFA Europa League", 9),
        new Entry("France", "Ligue 1", 10),
        new Entry("World", "UEFA Europa Conference League", 11),
        new Entry("World", "UEFA Conference League", 11),
        new Entry("World", "UEFA Super Cup", 11),
        new Entry("World", "FIFA Club World Cup", 11),
        new Entry("Portugal", "Primeira Liga", 13),
        new Entry("England", "Championship", 14),
        // Büyük ulusal kupalar
        new Entry("England", "FA Cup", 15),
        new Entry("Spain", "Copa del Rey", 15),
        new Entry("Italy", "Coppa Italia", 15),
        new Entry("Italy", "Super Cup", 15),
        new Entry("Germany", "DFB Pokal", 15),
        new Entry("France", "Coupe de France", 16),
        new Entry("England", "League Cup", 16),
        new Entry("England", "EFL Trophy", 17),
        new Entry("Portugal", "Taça de Portugal", 17),
        // Avrupa dışı büyük ligler ve kupalar. Suudi Arabistan Pro League listede yok: yalnızca Al-Nassr'ın maçları istenir, o da Popüler takımlar (popular_teams, Yönetim › Zamanlanmış işler) ile alınır.
        new Entry("Brazil", "Serie A", 18),
        new Entry("World", "CONMEBOL Libertadores", 18),
        new Entry("Argentina", "Liga Profesional Argentina", 19),
        new Entry("USA", "Major League Soccer", 19),
        new Entry("Mexico", "Liga MX", 20),
        new Entry("Brazil", "Copa Do Brasil", 20),
        new Entry("Turkey", "1. Lig", 21)
    );

    private PopularLeagues() {
    }

    /**
     * Gece işinde Süper Lig gibi her maçı alınan yerli kupa (sayı sınırına girmez).
     *
     * @param match Maç
     * @return Türkiye Kupası maçıysa true
     */
    public static boolean isTurkishCup(MatchSummary match) {
        String league = match.league();

        return "Turkey".equalsIgnoreCase(match.country()) && league != null
            && (league.equalsIgnoreCase("Türkiye Kupası") || league.equalsIgnoreCase("Turkiye Kupasi") || league.equalsIgnoreCase("Turkish Cup")
                || league.equalsIgnoreCase("Cup"));
    }

    /**
     * @param match Maç
     * @return Ligin popülerlik sırası (küçük olan önce); listede yoksa null
     */
    public static Integer rank(MatchSummary match) {
        return rank(match.country(), match.league());
    }

    /**
     * @param country Ülke
     * @param league Lig
     * @return Ligin popülerlik sırası (küçük olan önce); listede yoksa null
     */
    public static Integer rank(String country, String league) {
        for (Entry entry : RANKED) {
            if (entry.country().equalsIgnoreCase(country) && entry.league().equalsIgnoreCase(league)) {
                return entry.rank();
            }
        }

        return null;
    }
}