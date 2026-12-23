package com.matchforecast.backendv2.forecasts.engine;

import java.time.Duration;
import java.time.OffsetDateTime;
import java.time.ZoneId;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Objects;
import java.util.function.Function;
import java.util.stream.Stream;

import com.matchforecast.backendv2.matches.Coaches.CoachRecord;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * Küçük etkiler: yeni teknik direktör, maç yoğunluğu, seyahat ve penaltıcı; v1'deki MatchNotes ile aynı satırlar. İsteme "Ek bilgiler" olarak girer.
 * Hesaba sayı olarak katılmazlar: geçmiş maçlarda etkileri güvenle ölçülemedi, model yalnızca hafifçe dikkate alır.
 * Derbi, tarafsız saha, seyircisiz maç ve aradaki maçlar da burada yazılır; bunların sayısal etkisi GoalBaseline'dadır.
 * Bilgisi olmayan madde yazılmaz.
 */
public final class MatchNotes {

    public static final int NEW_COACH_DAYS = 45;
    public static final int BUSY_DAYS = 14;
    // Bu kadar maçtan az oynanmışsa yoğunluk yazılmaz.
    public static final int BUSY_MATCHES = 4;
    public static final double LONG_TRIP_KM = 300;
    private static final int MIN_PENALTIES = 2;

    private static final Duration SAME_MATCH = Duration.ofMinutes(30);
    private static final ZoneId ISTANBUL = ZoneId.of("Europe/Istanbul");

    private MatchNotes() {
    }

    /**
     * Bir takımın verileri.
     *
     * @param name Takımın adı
     * @param recent Oynanmış son maçları
     * @param players Oyuncularının sezon istatistiği
     * @param coach Teknik direktör kaydı; yoksa null
     */
    public record Side(String name, List<TeamRecentMatch> recent, List<PlayerSeasonStats> players, CoachRecord coach) {
    }

    /**
     * Maçın ortamı.
     *
     * @param derby Büyük rekabet (Derbies)
     * @param neutral Tarafsız saha (VenueEffect)
     * @param closedDoors Seyircisiz maç
     * @param meetings Aradaki maçlar, ev sahibinin gözünden
     */
    public record Setting(boolean derby, boolean neutral, boolean closedDoors, List<TeamRecentMatch> meetings) {

        public static final Setting NONE = new Setting(false, false, false, List.of());
    }

    /**
     * İstem satırlarını oluşturur.
     *
     * @param match Maç
     * @param home Ev sahibi
     * @param away Deplasman takımı
     * @param absences Eksik oyuncular (penaltıcının durumu için)
     * @param awayTripKm Deplasman takımının yolu (km); bilinmiyorsa null
     * @param setting Maçın ortamı
     * @return Satırlar; bilgi yoksa boş liste
     */
    public static List<String> build(MatchSummary match, Side home, Side away, List<TeamAbsence> absences, Double awayTripKm,
                                     Setting setting) {
        List<String> lines = new ArrayList<>();
        if (setting.derby()) {
            lines.add("Derbi: iki takım arasında büyük rekabet var.");
        }

        if (setting.neutral()) {
            lines.add("Tarafsız saha: ev sahibi avantajı yok.");
        }

        if (setting.closedDoors()) {
            lines.add("Seyircisiz maç: ev sahibi avantajı azalır.");
        }

        List<String> meetings = HeadToHead.before(setting.meetings(), match).stream().limit(HeadToHead.COUNT).map(MatchNotes::meeting).toList();
        if (!meetings.isEmpty()) {
            lines.add("Aradaki son " + meetings.size() + " maç (" + home.name() + " açısından, en yeni önce): " + String.join(", ", meetings) + ".");
        }

        add(lines, "Yeni teknik direktör", home, away, side -> newCoach(side, match.kickoff()));
        add(lines, "Maç yoğunluğu (son " + BUSY_DAYS + " gün)", home, away, side -> busy(side, match.kickoff()));
        if (awayTripKm != null && awayTripKm >= LONG_TRIP_KM) {
            lines.add("Seyahat: " + away.name() + " yaklaşık " + (long) (Math.rint(awayTripKm / 50) * 50) + " km yol geliyor.");
        }

        add(lines, "Penaltıcı", home, away, side -> penaltyTaker(side, absences));

        return lines;
    }

    // "G 2-1 (iç saha, 2026)"
    private static String meeting(TeamRecentMatch match) {
        int difference = match.goalsFor() - match.goalsAgainst();

        return (difference > 0 ? "G " : difference == 0 ? "B " : "M ") + match.goalsFor() + "-" + match.goalsAgainst() + " ("
            + (Boolean.TRUE.equals(match.isHome()) ? "iç saha" : "deplasman") + ", " + match.kickoff().getYear() + ")";
    }

    private static void add(List<String> lines, String title, Side home, Side away, Function<Side, String> describe) {
        List<String> parts = Stream.of(home, away).map(describe).filter(Objects::nonNull).toList();
        if (!parts.isEmpty()) {
            lines.add(title + ": " + String.join("; ", parts) + ".");
        }
    }

    private static String newCoach(Side side, OffsetDateTime kickoff) {
        CoachRecord coach = side.coach();
        if (coach == null || coach.current() == null || coach.currentSince() == null) {
            return null;
        }

        long days = ChronoUnit.DAYS.between(coach.currentSince(), kickoff.atZoneSameInstant(ISTANBUL).toLocalDate());

        return days >= 0 && days <= NEW_COACH_DAYS ? side.name() + " " + coach.current() + " (" + days + " gündür görevde)" : null;
    }

    private static String busy(Side side, OffsetDateTime kickoff) {
        long count = side.recent().stream()
            .filter(m -> m.kickoff().isBefore(kickoff.minus(SAME_MATCH)) && !m.kickoff().isBefore(kickoff.minusDays(BUSY_DAYS)))
            .count();

        return count >= BUSY_MATCHES ? side.name() + " " + count + " maç oynadı" : null;
    }

    private static String penaltyTaker(Side side, List<TeamAbsence> absences) {
        PlayerSeasonStats taker = side.players().stream()
            .min(Comparator.comparingInt(PlayerSeasonStats::penaltiesScored).thenComparingInt(PlayerSeasonStats::minutes).reversed())
            .orElse(null);
        if (taker == null || taker.penaltiesScored() < MIN_PENALTIES) {
            return null;
        }

        boolean missing = absences.stream().anyMatch(a -> side.name().equals(a.team()) && !TeamAbsence.DOUBTFUL.equals(a.status())
            && ((a.playerId() != null && a.playerId() == taker.playerId()) || (taker.name() != null && taker.name().equalsIgnoreCase(a.player()))));

        return side.name() + " " + taker.name() + " (" + taker.penaltiesScored() + " penaltı golü" + (missing ? ", bu maçta eksik" : "") + ")";
    }
}
