package com.matchforecast.backendv2.accuracy;

import java.time.DateTimeException;
import java.time.Instant;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Map;
import java.util.function.Function;
import java.util.stream.Collectors;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.models.response.accuracy.AccuracyBucket;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyDay;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyMarket;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyMatch;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyRecentPageResponse;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyReportResponse;
import com.matchforecast.backendv2.models.response.accuracy.AccuracySummaryMarket;
import com.matchforecast.backendv2.models.response.accuracy.AccuracySummaryResponse;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyTotals;

/**
 * Ana sayfadaki isabet şeridi ve "Son değerlendirilen maçlar" listesi; v1'deki AccuracySummaryController'ın saf kuralları.
 * - Seçilmiş tahmin sayısı MIN_PICKS'ten azsa oran null döner; frontend şeridi göstermez (az örnekle yanıltıcı oran).
 * - Sayfalama imleçlidir (keyset): imleç son satırın başlama anı ve fikstür numarasıdır, sonraki sayfa "bundan eski" maçlardır. Liste değişse de sayfalar kaymaz.
 */
public final class AccuracySummaries {

    public static final int DAYS = 30;
    public static final int MIN_PICKS = 30;
    public static final int MIN_RESULT_MATCHES = 20;
    public static final int RECENT_COUNT = 5;
    // Misafirin ana sayfasında üyeye göre daha az bölüm vardır; boş kalmasın diye liste daha uzundur.
    public static final int GUEST_RECENT_COUNT = 10;
    public static final int TREND_DAYS = 14;
    // Günlük oran bu kadar tahminden azsa çizgide boşluk bırakılır (2-3 tahminlik gün %0 / %100 diye zıplamasın).
    public static final int MIN_DAY_PICKS = 5;
    // Kalibrasyon cümlesi için aralıkta en az bu kadar tahmin olmalı.
    public static final int MIN_BUCKET_PICKS = 20;
    private static final int MARKET_COUNT = 5;

    private AccuracySummaries() {
    }

    /**
     * Sayfalama imleci: başlama anı (epoch ms) ve fikstür numarası.
     *
     * @param kickoff Başlama anı
     * @param fixtureId Fikstür numarası
     */
    public record Cursor(Instant kickoff, int fixtureId) {
    }

    /**
     * @param report 30 günlük rapor (recent: dönemin bütün maçları)
     * @return Özet
     */
    public static AccuracySummaryResponse summarize(AccuracyReportResponse report) {
        AccuracyTotals totals = report.totals();
        AccuracyRecentPageResponse page = page(report.recent(), null, RECENT_COUNT);
        Double resultAccuracy = totals.evaluated() >= MIN_RESULT_MATCHES ? totals.resultAccuracy() : null;
        if (totals.picks() < MIN_PICKS) {
            return new AccuracySummaryResponse(DAYS, totals.picks(), null, List.of(), page.items(), null, null, totals.evaluated(), resultAccuracy, null, null,
                page.nextCursor());
        }

        List<AccuracyMarket> byPicks = report.markets().stream().sorted(Comparator.comparingInt(AccuracyMarket::picks).reversed()).toList();
        List<AccuracySummaryMarket> markets = byPicks.stream()
            .filter(m -> m.hitRate() != null)
            .limit(MARKET_COUNT)
            .map(m -> new AccuracySummaryMarket(m.market(), m.label(), m.picks(), m.hitRate()))
            .toList();

        return new AccuracySummaryResponse(DAYS, totals.picks(), totals.pickHitRate(), markets, page.items(), trend(report), calibration(report), totals.evaluated(),
            resultAccuracy, report.calibration().stream().filter(b -> b.picks() > 0).toList(), byPicks.stream().filter(m -> m.picks() > 0).toList(),
            page.nextCursor());
    }

    /**
     * En yeni önce sıralı listeden imleçten sonraki en çok size maçı keser.
     * "Sonra" başlama anı daha eski, aynı anda fikstür numarası daha küçük demektir. İmlecin maçı listeden silinmiş olsa da karşılaştırma değerle yapılır.
     *
     * @param recent Başlama anı ve fikstür numarasına göre azalan sıralı maçlar
     * @param before Önceki sayfanın son satırı; null ise ilk sayfa
     * @param size Sayfadaki maç sayısı (üyede RECENT_COUNT, misafirde GUEST_RECENT_COUNT)
     * @return Sayfa
     */
    public static AccuracyRecentPageResponse page(List<AccuracyMatch> recent, Cursor before, int size) {
        List<AccuracyMatch> items = new ArrayList<>(recent.stream()
            .filter(m -> before == null || m.kickoff().toInstant().isBefore(before.kickoff())
                || (m.kickoff().toInstant().equals(before.kickoff()) && m.fixtureId() < before.fixtureId()))
            .limit(size + 1L)
            .toList());
        boolean hasMore = items.size() > size;
        if (hasMore) {
            items.remove(size);
        }

        return new AccuracyRecentPageResponse(items, hasMore ? cursor(items.get(items.size() - 1)) : null);
    }

    /**
     * @param match Maç satırı
     * @return İmleç ("1766340000000_1234")
     */
    public static String cursor(AccuracyMatch match) {
        return match.kickoff().toInstant().toEpochMilli() + "_" + match.fixtureId();
    }

    /**
     * @param text İmleç
     * @return Başlama anı ve fikstür numarası; biçim hatalıysa null
     */
    public static Cursor parseCursor(String text) {
        String[] parts = text.split("_");
        if (parts.length != 2) {
            return null;
        }

        try {
            return new Cursor(Instant.ofEpochMilli(Long.parseLong(parts[0])), Integer.parseInt(parts[1]));
        } catch (NumberFormatException | DateTimeException ex) {
            return null;
        }
    }

    /**
     * Son TREND_DAYS gün; eksik günler 0 tahminle doldurulur ki çizgi gün gün ilerlesin. Az tahminli günün oranı boş.
     *
     * @param report Rapor
     * @return Günler (eskiden yeniye)
     */
    public static List<AccuracyDay> trend(AccuracyReportResponse report) {
        Map<LocalDate, AccuracyDay> byDate = (report.daily() == null ? List.<AccuracyDay>of() : report.daily()).stream()
            .collect(Collectors.toMap(AccuracyDay::date, Function.identity()));

        return IntStream.range(0, TREND_DAYS)
            .mapToObj(i -> report.to().plusDays(i - TREND_DAYS + 1L))
            .map(date -> {
                AccuracyDay day = byDate.get(date);
                if (day == null) {
                    return new AccuracyDay(date, 0, 0, null);
                }

                return new AccuracyDay(date, day.picks(), day.hits(), day.picks() >= MIN_DAY_PICKS ? day.hitRate() : null);
            })
            .toList();
    }

    /**
     * @param report Rapor
     * @return En çok örneği olan %60 ve üzeri güven aralığı; yeterli örnek yoksa null
     */
    public static AccuracyBucket calibration(AccuracyReportResponse report) {
        return report.calibration().stream()
            .filter(b -> b.from() >= 60 && b.picks() >= MIN_BUCKET_PICKS && b.hitRate() != null)
            .max(Comparator.comparingInt(AccuracyBucket::picks).thenComparing(Comparator.comparingInt(AccuracyBucket::from).reversed()))
            .orElse(null);
    }

    /**
     * Giriş ekranında gösterilecek maç: en yeni değerlendirilen ve en az bir seçilmiş tahmini olan maç.
     *
     * @param recent Son değerlendirilen maçlar (en yeni önce)
     * @return Maç; yoksa null
     */
    public static AccuracyMatch showcaseCandidate(List<AccuracyMatch> recent) {
        return recent.stream().filter(m -> m.picks() > 0).findFirst().orElse(null);
    }
}