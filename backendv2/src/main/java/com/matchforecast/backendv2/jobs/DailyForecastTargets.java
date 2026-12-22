package com.matchforecast.backendv2.jobs;

import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.stream.Stream;

import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.MatchSummary;

/**
 * Gece analizinin maç seçimi; v1'deki DailyForecastJob.SelectTargets ile aynı kurallar.
 * - Hedef gün: 23:00'ten sonraki çalışma ertesi günün maçlarını hazırlar (v1'deki MatchDay.Target).
 * - Kontenjansız: günün tüm Süper Lig ve Türkiye Kupası maçları ile popüler takımların (popular_teams) maçları, başlama saatine göre.
 * - Popüler ligler: bunların dışında, lig sırası sonra başlama saatiyle ilk popularCount maç.
 * - Yalnızca hedef günde (İstanbul) başlayan ve analizi hâlâ açık maçlar; üst sınır maxMatches (önce popüler liglerin sonundakiler kesilir).
 */
public final class DailyForecastTargets {

    /**
     * Maç günü bir saat önce başlar: 23:45 gece işi ertesi günün maçları için çalışır.
     */
    public static final Duration MATCH_DAY_LEAD = Duration.ofHours(1);

    private DailyForecastTargets() {
    }

    /**
     * Çalışmanın hedef günü.
     *
     * @param now Şimdi
     * @return Hedef gün (İstanbul)
     */
    public static LocalDate targetDay(OffsetDateTime now) {
        return now.plus(MATCH_DAY_LEAD).atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
    }

    /**
     * Hedef maçlar.
     *
     * @param all Günün maçları
     * @param day Hedef gün
     * @param popularCount Popüler liglerden alınacak maç sayısı
     * @param popularTeams Popüler takımların API-Football numaraları
     * @param now Şimdi (analizi kapanmış maçları ayırmak için)
     * @param maxMatches Üst sınır
     * @return Sıralı hedef maçlar
     */
    public static List<MatchSummary> select(List<MatchSummary> all, LocalDate day, int popularCount, Set<Integer> popularTeams, OffsetDateTime now,
                                            int maxMatches) {
        List<MatchSummary> upcoming = all.stream()
            .filter(m -> m.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate().equals(day))
            .filter(m -> ForecastService.closedReason(m, now) == null)
            .toList();
        Stream<MatchSummary> domestic = upcoming.stream()
            .filter(m -> isDomestic(m, popularTeams))
            .sorted(Comparator.comparing(MatchSummary::kickoff));
        Stream<MatchSummary> popular = upcoming.stream()
            .filter(m -> !isDomestic(m, popularTeams) && PopularLeagues.rank(m) != null)
            .sorted(Comparator.comparing((MatchSummary m) -> PopularLeagues.rank(m)).thenComparing(MatchSummary::kickoff))
            .limit(Math.max(0, popularCount));

        // Kontenjansız maçlar önce: üst sınır aşılırsa önce popüler liglerin son sıradakileri kesilir.
        Map<Integer, MatchSummary> distinct = new LinkedHashMap<>();
        Stream.concat(domestic, popular).forEach(m -> distinct.putIfAbsent(m.id(), m));

        return distinct.values().stream().limit(Math.max(0, maxMatches)).toList();
    }

    /**
     * Kontenjansız alınan maç: Süper Lig, Türkiye Kupası ya da popüler takımın maçı (hazırlık maçı hariç).
     *
     * @param match Maç
     * @param popularTeams Popüler takımlar
     * @return Kontenjansızsa true
     */
    public static boolean isDomestic(MatchSummary match, Set<Integer> popularTeams) {
        return GuestLeague.HOME.contains(match) || PopularLeagues.isTurkishCup(match) || hasPopularTeam(match, popularTeams);
    }

    /**
     * Maç bugünkü kurallarla gece işine girebilir mi (kontenjan hariç): kontenjansız maç ya da popüler lig; v1'deki IsEligible.
     * Kayıtlı seçim okunurken kullanılır: listeden çıkarılan lig ya da popüler takımın maçı, iş yeniden çalışmadan düşer.
     *
     * @param match Maç
     * @param popularTeams Popüler takımlar
     * @return Girebiliyorsa true
     */
    public static boolean isEligible(MatchSummary match, Set<Integer> popularTeams) {
        return isDomestic(match, popularTeams) || PopularLeagues.rank(match) != null;
    }

    /**
     * Maçta popüler takımlardan biri var mı (hazırlık maçları hariç).
     *
     * @param match Maç
     * @param popularTeams Popüler takımlar
     * @return Varsa true
     */
    public static boolean hasPopularTeam(MatchSummary match, Set<Integer> popularTeams) {
        if (popularTeams == null || popularTeams.isEmpty()) {
            return false;
        }

        boolean contains = (match.homeTeamId() != null && popularTeams.contains(match.homeTeamId()))
            || (match.awayTeamId() != null && popularTeams.contains(match.awayTeamId()));

        return contains && (match.league() == null || !match.league().toLowerCase(Locale.ROOT).contains("friendlies"));
    }
}