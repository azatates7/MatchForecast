package com.matchforecast.backendv2.matches;

import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.function.BiFunction;

import com.matchforecast.backendv2.models.common.match.TeamRecentForm;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * Maç detayındaki "Son 5 maç" tablosu; v1'deki RecentForm.Before ve RecentForm.WithTravelAsync ile aynı kurallar.
 */
public final class RecentForms {

    public static final String HOME = "home";
    public static final String BUS = "bus";
    public static final String PLANE = "plane";

    // Deplasman şehri takımın şehrine en fazla bu kadar uzaksa otobüs, daha uzaksa uçak.
    public static final double BUS_DISTANCE_KM = 300;

    // Türkiye liglerinin API-Football numaraları (Süper Lig, 1. Lig, 2. Lig, 3. Lig).
    private static final Set<Integer> TURKISH_LEAGUES = Set.of(203, 204, 205, 552, 553, 554, 1027);
    // Saat farkı / yuvarlama payı: başlama saati aynı maç "bu maç" sayılır.
    private static final Duration SAME_MATCH = Duration.ofMinutes(30);

    private RecentForms() {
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

            matches.add(match.withTravel(travel));
        }

        return new TeamRecentForm(form.team(), matches);
    }

    /**
     * Takımın kendi liginde oynadığı son maç; ligi ve sezonu bundan anlaşılır (kupa ve Avrupa maçında).
     *
     * @param matches Takımın oynanmış maçları
     * @param kickoff Yalnızca bu andan önceki maçlar sayılır
     * @return Son lig maçı (lig numarası ve sezonu dolu); yoksa null
     */
    public static TeamRecentMatch lastLeagueMatch(List<TeamRecentMatch> matches, OffsetDateTime kickoff) {
        return matches.stream()
            .filter(m -> Boolean.TRUE.equals(m.isLeague()) && m.leagueId() != null && m.season() != null && m.kickoff().isBefore(kickoff))
            .max(Comparator.comparing(TeamRecentMatch::kickoff))
            .orElse(null);
    }

    /**
     * Takım Türkiye liglerinde mi oynuyor.
     *
     * @param matches Takımın oynanmış maçları
     * @param kickoff Yalnızca bu andan önceki maçlar sayılır
     * @return Son lig maçı bir Türkiye ligindeyse true
     */
    public static boolean playsInTurkey(List<TeamRecentMatch> matches, OffsetDateTime kickoff) {
        TeamRecentMatch last = lastLeagueMatch(matches, kickoff);

        return last != null && TURKISH_LEAGUES.contains(last.leagueId());
    }

    /**
     * @param all Takımın maçları
     * @return İç saha maçlarında en sık görülen şehir (büyük-küçük harf duyarsız; eşitlikte ilk görülen); yoksa null
     */
    public static String homeCity(List<TeamRecentMatch> all) {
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