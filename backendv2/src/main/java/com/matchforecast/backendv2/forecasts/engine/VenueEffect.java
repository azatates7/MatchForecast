package com.matchforecast.backendv2.forecasts.engine;

import java.text.Normalizer;
import java.util.List;
import java.util.Locale;
import java.util.Set;

import com.matchforecast.backendv2.matches.RecentForms;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * Maçın oynandığı yerin ev sahibi avantajına etkisi (GoalBaseline.withHomeAdvantage); v1'deki VenueEffect ile aynı kural.
 * - Tarafsız saha: süper kupa, final ve başka şehirde oynanan yarı final. Stat ev sahibinin kendi stadıysa (ör. final kendi sahasında) avantaj kalır.
 *   Türkiye Kupası'nda ilk turların adı da "Final" olabilir ve kulübün kendi şehrinde oynanır; bu yüzden tur adı tek başına yetmez.
 * - Seyircisiz maç: avantajın CLOSED_DOORS_SHARE kadarı kalır (2020-21 sezonu, beş lig: ev / deplasman gol farkı diğer sezonların yaklaşık %70'i).
 */
public final class VenueEffect {

    public static final double CLOSED_DOORS_SHARE = 0.7;

    private static final int GERMAN_SUPER_CUP = 529;

    // Süper kupalar: Türkiye, İspanya, İtalya, İngiltere (Community Shield), Fransa, UEFA, Almanya.
    private static final Set<Integer> SUPER_CUPS = Set.of(551, 556, 547, 528, 526, 531, GERMAN_SUPER_CUP);

    // Final oynanan, ev sahibinin şehrinde de olsa tarafsız sayılan statlar (plain ile sadeleştirilmiş).
    private static final List<String> NATIONAL_STADIUMS = List.of("wembley", "ataturk oly", "ataturk oli", "stade de france", "la cartuja",
        "olympiastadion berlin");

    private VenueEffect() {
    }

    /**
     * @param leagueId API-Football lig numarası; null olabilir
     * @return Süper kupaysa true
     */
    public static boolean isSuperCup(Integer leagueId) {
        return leagueId != null && SUPER_CUPS.contains(leagueId);
    }

    /**
     * @param match Maç
     * @param homeRecent Ev sahibinin oynanmış maçları (kendi stadı ve şehri için)
     * @return Tarafsız sahaysa true; stat bilinmiyorsa yalnızca süper kupada true (Almanya hariç, orada şampiyonun sahasında oynanır)
     */
    public static boolean isNeutral(MatchSummary match, List<TeamRecentMatch> homeRecent) {
        boolean superCup = isSuperCup(match.leagueId());
        if (!superCup && !"Final".equalsIgnoreCase(match.round()) && !"Semi-finals".equalsIgnoreCase(match.round())) {
            return false;
        }

        if (match.venueName() == null || match.venueName().isEmpty()) {
            return superCup && match.leagueId() != GERMAN_SUPER_CUP;
        }

        String venue = plain(match.venueName());
        boolean ownStadium = homeRecent.stream()
            .anyMatch(m -> Boolean.TRUE.equals(m.isHome()) && !isSuperCup(m.leagueId()) && m.venueName() != null && plain(m.venueName()).equals(venue));
        if (ownStadium) {
            return false;
        }

        String homeCity = RecentForms.homeCity(homeRecent);

        return superCup || NATIONAL_STADIUMS.stream().anyMatch(venue::contains)
            || (match.venueCity() != null && homeCity != null && !plain(match.venueCity()).equals(plain(homeCity)));
    }

    // Küçük harf, aksan işaretsiz: "Atatürk Olimpiyat" => "ataturk olimpiyat".
    private static String plain(String text) {
        return Normalizer.normalize(text, Normalizer.Form.NFD).replaceAll("\\p{M}+", "").toLowerCase(Locale.ROOT);
    }
}
