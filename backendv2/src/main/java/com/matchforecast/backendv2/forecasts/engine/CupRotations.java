package com.matchforecast.backendv2.forecasts.engine;

import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;

import com.matchforecast.backendv2.matches.MatchDataParsers;
import com.matchforecast.backendv2.matches.RecentForms;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.CupRotation;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;

/**
 * Ulusal kupa maçında takımın yedek kadroyla çıkma ihtimali (düşük / orta / yüksek); v1'deki CupRotations.
 * - Resmi 11 açıklandıysa ondan: dinlendirilen düzenli oyuncu sayısı.
 * - Açıklanmadıysa nedenlerin puanından: rakip alt ligden (2), birkaç gün sonra maç var (1), o maç Avrupa kupası (1), son iki haftada çok maç (1), erken tur (1); derbi 2 puan düşürür.
 * - Muhtemel 11'de düzenli oyuncu eksikse (sakat ve cezalılar hariç) seviye en az orta, 4 ve üzerinde yüksek olur. Muhtemel 11 seviyeyi düşürmez: çoğu zaman son maçın 11'idir.
 * Yalnızca bilgidir, sayıya katılmaz (ölçüm v1'de ve docs/forecast-model.md'de).
 */
public final class CupRotations {

    public static final String LOWER_LEAGUE_OPPONENT = "LowerLeagueOpponent";
    public static final String NEXT_MATCH_SOON = "NextMatchSoon";
    public static final String EUROPEAN_NEXT = "EuropeanNext";
    public static final String BUSY = "Busy";
    public static final String EARLY_ROUND = "EarlyRound";
    public static final String OFFICIAL_LINEUP = "OfficialLineup";
    public static final String PROBABLE_LINEUP = "ProbableLineup";

    private static final double LEAGUE_GAP = 100;
    private static final int MANY_RESTED = 4;
    private static final Duration SOON = Duration.ofHours(108);
    private static final Duration SAME_MATCH = Duration.ofMinutes(30);

    private CupRotations() {
    }

    /**
     * İki takımın yedek kadro ihtimali.
     *
     * @param match Maç
     * @param home Ev sahibi
     * @param away Deplasman takımı
     * @param derby Büyük rekabet mi (Derbies)
     * @return İki satır; ulusal kupa maçı değilse boş
     */
    public static List<CupRotation> of(MatchSummary match, InsightSide home, InsightSide away, boolean derby) {
        if ("World".equals(match.country()) || !Boolean.FALSE.equals(MatchDataParsers.isLeagueRound(match.round())) || match.leagueId() == null
            || VenueEffect.isSuperCup(match.leagueId())) {
            return List.of();
        }

        return List.of(row(match, home, away, derby), row(match, away, home, derby));
    }

    private static CupRotation row(MatchSummary match, InsightSide side, InsightSide opponent, boolean derby) {
        if (side.restedRegulars() != null) {
            int rested = side.restedRegulars();

            return new CupRotation(side.team(), rested >= MANY_RESTED ? MatchInsights.HIGH : rested > 0 ? MatchInsights.MEDIUM : MatchInsights.LOW,
                List.of(OFFICIAL_LINEUP), rested);
        }

        List<String> reasons = new ArrayList<>();
        int score = derby ? -2 : 0;
        if (isLowerLeague(side, opponent, match)) {
            reasons.add(LOWER_LEAGUE_OPPONENT);
            score += 2;
        }

        TeamNextMatch next = side.next().stream().filter(m -> m.kickoff().isAfter(match.kickoff().plus(SAME_MATCH)))
            .min(Comparator.comparing(TeamNextMatch::kickoff)).orElse(null);
        if (next != null && Duration.between(match.kickoff(), next.kickoff()).compareTo(SOON) <= 0) {
            boolean european = next.competition().toLowerCase(Locale.ROOT).startsWith("uefa");
            reasons.add(european ? EUROPEAN_NEXT : NEXT_MATCH_SOON);
            score += european ? 2 : 1;
        }

        OffsetDateTime from = match.kickoff().minusDays(MatchNotes.BUSY_DAYS);
        long played = side.recent().stream()
            .filter(m -> m.kickoff().isBefore(match.kickoff().minus(SAME_MATCH)) && !m.kickoff().isBefore(from))
            .count();
        if (played >= MatchNotes.BUSY_MATCHES) {
            reasons.add(BUSY);
            score++;
        }

        // "Quarter-finals", "Semi-finals" ve "Final" hariç turlar.
        if (!match.round().toLowerCase(Locale.ROOT).contains("final")) {
            reasons.add(EARLY_ROUND);
            score++;
        }

        int missing = side.probableRested() == null ? 0 : side.probableRested();
        if (missing > 0) {
            reasons.add(0, PROBABLE_LINEUP);
        }

        return new CupRotation(side.team(), score >= 4 || missing >= MANY_RESTED ? MatchInsights.HIGH
            : score >= 2 || missing > 0 ? MatchInsights.MEDIUM : MatchInsights.LOW, reasons, missing > 0 ? missing : null);
    }

    // Rakibin ligi listede yoksa (bölgesel lig): üst lig takımının ulusal kupadaki rakibi son maçlarında o ligde oynamadıysa alt ligdendir.
    private static boolean isLowerLeague(InsightSide side, InsightSide opponent, MatchSummary match) {
        Double own = strength(side, match);
        Double other = strength(opponent, match);
        if (own != null && other != null) {
            return own - other >= LEAGUE_GAP;
        }

        TeamRecentMatch last = RecentForms.lastLeagueMatch(side.recent(), match.kickoff());

        return last != null && LeagueStrength.isTop(last.leagueId()) && !opponent.recent().isEmpty()
            && opponent.recent().stream().noneMatch(m -> last.leagueId().equals(m.leagueId()));
    }

    private static Double strength(InsightSide side, MatchSummary match) {
        TeamRecentMatch last = RecentForms.lastLeagueMatch(side.recent(), match.kickoff());

        return last == null ? null : LeagueStrength.offset(last.leagueId());
    }
}
