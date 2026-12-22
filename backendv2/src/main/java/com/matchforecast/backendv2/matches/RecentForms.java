package com.matchforecast.backendv2.matches;

import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.function.BiFunction;

import com.matchforecast.backendv2.matches.MatchData.TeamRecentMatch;

/**
 * Maç detayındaki "Son 5 maç" tablosu; v1'deki RecentForm.Before ve RecentForm.WithTravelAsync ile aynı kurallar.
 */
public final class RecentForms {

    public static final String HOME = "home";
    public static final String BUS = "bus";
    public static final String PLANE = "plane";

    // Deplasman şehri takımın şehrine en fazla bu kadar uzaksa otobüs, daha uzaksa uçak.
    public static final double BUS_DISTANCE_KM = 300;

    // Saat farkı / yuvarlama payı: başlama saati aynı maç "bu maç" sayılır.
    private static final Duration SAME_MATCH = Duration.ofMinutes(30);

    private RecentForms() {
    }

    /**
     * V1'deki MatchRecentForm.
     *
     * @param home Ev sahibinin son maçları
     * @param away Deplasmanın son maçları
     */
    public record MatchRecentForm(TeamRecentForm home, TeamRecentForm away) {
    }

    /**
     * V1'deki TeamRecentForm.
     *
     * @param team Takım
     * @param last Bu maçtan önceki son 5 maç, en yeni önce
     */
    public record TeamRecentForm(String team, List<TeamRecentMatch> last) {
    }

    /**
     * Bu maçtan önce oynanan son 5 maç, en yeni önce; bitmiş maç açılsa da maçın kendisi listeye girmez.
     *
     * @param team Takım
     * @param recent Takımın oynanmış maçları
     * @param kickoff Bu maçın başlama zamanı
     * @return Son 5 maç
     */
    public static TeamRecentForm before(String team, List<TeamRecentMatch> recent, OffsetDateTime kickoff) {
        OffsetDateTime limit = kickoff.minus(SAME_MATCH);

        return new TeamRecentForm(team, recent.stream()
            .filter(match -> match.kickoff().isBefore(limit))
            .sorted(Comparator.comparing(TeamRecentMatch::kickoff).reversed())
            .limit(5)
            .toList());
    }

    /**
     * Her maça yolculuk türü ekler: iç saha, otobüs (aynı ya da yakın şehir) veya uçak. Mesafe bulunamazsa boş kalır.
     * Takımın şehri iç saha maçlarında en sık görülen stat şehridir; bilinmiyorsa yedek şehir (ev sahibinde bu maçın stadı).
     *
     * @param form Son 5 maç
     * @param all Takımın oynanmış tüm maçları (şehir tespiti için)
     * @param fallbackCity Yedek şehir; yoksa null
     * @param distanceKm İki şehir arası mesafe (km; bulunamazsa null)
     * @return Yolculuk türü doldurulmuş form
     */
    public static TeamRecentForm withTravel(TeamRecentForm form, List<TeamRecentMatch> all, String fallbackCity,
                                            BiFunction<String, String, Double> distanceKm) {
        String homeCity = homeCity(all);
        if (homeCity == null) {
            homeCity = fallbackCity;
        }

        List<TeamRecentMatch> matches = new ArrayList<>();
        for (TeamRecentMatch match : form.last()) {
            String travel = null;
            if (Boolean.TRUE.equals(match.isHome())) {
                travel = HOME;
            } else if (Boolean.FALSE.equals(match.isHome()) && homeCity != null && match.venueCity() != null) {
                if (match.venueCity().equalsIgnoreCase(homeCity)) {
                    travel = BUS;
                } else {
                    Double km = distanceKm.apply(homeCity, match.venueCity());
                    if (km != null) {
                        travel = km <= BUS_DISTANCE_KM ? BUS : PLANE;
                    }
                }
            }

            matches.add(new TeamRecentMatch(match.kickoff(), match.competition(), match.result(), match.fixtureId(), match.opponent(), match.isHome(),
                match.goalsFor(), match.goalsAgainst(), match.venueCity(), travel, match.isLeague()));
        }

        return new TeamRecentForm(form.team(), matches);
    }

    /**
     * @param all Takımın maçları
     * @return İç saha maçlarında en sık görülen şehir (büyük-küçük harf duyarsız; eşitlikte ilk görülen); yoksa null
     */
    static String homeCity(List<TeamRecentMatch> all) {
        Map<String, String> firstSpelling = new LinkedHashMap<>();
        Map<String, Integer> counts = new LinkedHashMap<>();
        for (TeamRecentMatch match : all) {
            if (Boolean.TRUE.equals(match.isHome()) && match.venueCity() != null && !match.venueCity().isBlank()) {
                String key = match.venueCity().toLowerCase(Locale.ROOT);
                firstSpelling.putIfAbsent(key, match.venueCity());
                counts.merge(key, 1, Integer::sum);
            }
        }

        String best = null;
        int bestCount = 0;
        for (Map.Entry<String, Integer> entry : counts.entrySet()) {
            if (entry.getValue() > bestCount) {
                best = entry.getKey();
                bestCount = entry.getValue();
            }
        }

        return best == null ? null : firstSpelling.get(best);
    }
}