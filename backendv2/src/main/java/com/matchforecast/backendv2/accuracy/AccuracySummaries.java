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

import com.matchforecast.backendv2.accuracy.AccuracyReport.Bucket;
import com.matchforecast.backendv2.accuracy.AccuracyReport.Day;
import com.matchforecast.backendv2.accuracy.AccuracyReport.Label;
import com.matchforecast.backendv2.accuracy.AccuracyReport.Market;
import com.matchforecast.backendv2.accuracy.AccuracyReport.Match;
import com.matchforecast.backendv2.accuracy.AccuracyReport.Report;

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
     * Ana sayfa isabet şeridi; v1'deki AccuracySummaryResponse ile aynı alanlar.
     *
     * @param days Dönem (30 gün)
     * @param picks Seçilmiş tahmin
     * @param pickHitRate Seçilmiş tahmin isabeti; örnek azsa null
     * @param markets En çok tahmin yapılan türler (en fazla 5)
     * @param recent Son değerlendirilen maçların ilk sayfası
     * @param daily Son 14 günün günlük isabeti; örnek azsa null
     * @param calibration "%70–79 dediklerimizin %72'si tuttu" aralığı; yoksa null
     * @param resultMatches Değerlendirilen maç
     * @param resultAccuracy Maç sonucu isabeti; maç az ise null
     * @param buckets Güven aralıklarına göre isabet; örnek azsa null
     * @param marketStats Tahmin türüne göre isabet; örnek azsa null
     * @param recentNext Sonraki sayfanın imleci; yoksa null
     */
    public record Summary(int days, int picks, Double pickHitRate, List<SummaryMarket> markets, List<Match> recent, List<Day> daily,
                          Bucket calibration, int resultMatches, Double resultAccuracy, List<Bucket> buckets, List<Market> marketStats,
                          String recentNext) {

        /**
         * @param page Son değerlendirilen maçların sayfası
         * @return Listesi değiştirilmiş kopya
         */
        public Summary withRecent(RecentPage page) {
            return new Summary(days, picks, pickHitRate, markets, page.items(), daily, calibration, resultMatches, resultAccuracy, buckets, marketStats,
                page.nextCursor());
        }
    }

    /**
     * @param market Tür
     * @param label Ekrandaki ad
     * @param picks Tahmin
     * @param hitRate İsabet
     */
    public record SummaryMarket(String market, Label label, int picks, Double hitRate) {
    }

    /**
     * @param items Sayfadaki maçlar
     * @param nextCursor Sonraki sayfanın imleci; son sayfadaysa null
     */
    public record RecentPage(List<Match> items, String nextCursor) {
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
    public static Summary summarize(Report report) {
        AccuracyReport.Totals totals = report.totals();
        RecentPage page = page(report.recent(), null, RECENT_COUNT);
        Double resultAccuracy = totals.evaluated() >= MIN_RESULT_MATCHES ? totals.resultAccuracy() : null;
        if (totals.picks() < MIN_PICKS) {
            return new Summary(DAYS, totals.picks(), null, List.of(), page.items(), null, null, totals.evaluated(), resultAccuracy, null, null,
                page.nextCursor());
        }

        List<Market> byPicks = report.markets().stream().sorted(Comparator.comparingInt(Market::picks).reversed()).toList();
        List<SummaryMarket> markets = byPicks.stream()
            .filter(m -> m.hitRate() != null)
            .limit(MARKET_COUNT)
            .map(m -> new SummaryMarket(m.market(), m.label(), m.picks(), m.hitRate()))
            .toList();

        return new Summary(DAYS, totals.picks(), totals.pickHitRate(), markets, page.items(), trend(report), calibration(report), totals.evaluated(),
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
    public static RecentPage page(List<Match> recent, Cursor before, int size) {
        List<Match> items = new ArrayList<>(recent.stream()
            .filter(m -> before == null || m.kickoff().toInstant().isBefore(before.kickoff())
                || (m.kickoff().toInstant().equals(before.kickoff()) && m.fixtureId() < before.fixtureId()))
            .limit(size + 1L)
            .toList());
        boolean hasMore = items.size() > size;
        if (hasMore) {
            items.remove(size);
        }

        return new RecentPage(items, hasMore ? cursor(items.get(items.size() - 1)) : null);
    }

    /**
     * @param match Maç satırı
     * @return İmleç ("1766340000000_1234")
     */
    public static String cursor(Match match) {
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
    public static List<Day> trend(Report report) {
        Map<LocalDate, Day> byDate = (report.daily() == null ? List.<Day>of() : report.daily()).stream()
            .collect(Collectors.toMap(Day::date, Function.identity()));

        return IntStream.range(0, TREND_DAYS)
            .mapToObj(i -> report.to().plusDays(i - TREND_DAYS + 1L))
            .map(date -> {
                Day day = byDate.get(date);
                if (day == null) {
                    return new Day(date, 0, 0, null);
                }

                return new Day(date, day.picks(), day.hits(), day.picks() >= MIN_DAY_PICKS ? day.hitRate() : null);
            })
            .toList();
    }

    /**
     * @param report Rapor
     * @return En çok örneği olan %60 ve üzeri güven aralığı; yeterli örnek yoksa null
     */
    public static Bucket calibration(Report report) {
        return report.calibration().stream()
            .filter(b -> b.from() >= 60 && b.picks() >= MIN_BUCKET_PICKS && b.hitRate() != null)
            .max(Comparator.comparingInt(Bucket::picks).thenComparing(Comparator.comparingInt(Bucket::from).reversed()))
            .orElse(null);
    }

    /**
     * Giriş ekranında gösterilecek maç: en yeni değerlendirilen ve en az bir seçilmiş tahmini olan maç.
     *
     * @param recent Son değerlendirilen maçlar (en yeni önce)
     * @return Maç; yoksa null
     */
    public static Match showcaseCandidate(List<Match> recent) {
        return recent.stream().filter(m -> m.picks() > 0).findFirst().orElse(null);
    }
}