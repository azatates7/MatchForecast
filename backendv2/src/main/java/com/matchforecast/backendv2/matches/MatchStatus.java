package com.matchforecast.backendv2.matches;

import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.Locale;
import java.util.Set;

/**
 * API-Football maç durumları; v1'deki MatchStatus ile aynı kurallar.
 */
public final class MatchStatus {

    /**
     * Oynanması bitmiş ya da artık oynanmayacak maçlar: normal süre, uzatma, penaltı, hükmen, iptal, yarıda kalan, ertelenen.
     */
    private static final Set<String> FINISHED = Set.of("FT", "AET", "PEN", "AWD", "WO", "CANC", "ABD", "PST");

    /**
     * Devam eden maçlar: 1. yarı, devre arası, 2. yarı, uzatma, uzatma arası, penaltılar, askıda, kesinti.
     */
    private static final Set<String> LIVE = Set.of("1H", "HT", "2H", "ET", "BT", "P", "SUSP", "INT", "LIVE");

    private MatchStatus() {
    }

    /**
     * @param status Durum kodu
     * @return Bitmiş / oynanmayacaksa true
     */
    public static boolean isFinished(String status) {
        return status != null && FINISHED.contains(status.toUpperCase(Locale.ROOT));
    }

    /**
     * @param status Durum kodu
     * @return Devam ediyorsa true
     */
    public static boolean isLive(String status) {
        return status != null && LIVE.contains(status.toUpperCase(Locale.ROOT));
    }

    /**
     * Başlama saatinin üzerinden 3 saat geçtiği halde hâlâ "NS" görünen maç (canlı takibi olmayan ligler); normal bir maç bu sürede biter.
     *
     * @param status Durum kodu
     * @param kickoff Başlama zamanı
     * @param now Şu an
     * @return Takılı kalmışsa true
     */
    public static boolean isStaleNotStarted(String status, OffsetDateTime kickoff, OffsetDateTime now) {
        return "NS".equalsIgnoreCase(status) && Duration.between(kickoff, now).compareTo(Duration.ofHours(3)) > 0;
    }
}