package com.matchforecast.backendv2.accuracy;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.Arrays;
import java.util.List;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyBucket;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyDay;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyMarket;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyMatch;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyRecentPageResponse;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyReportResponse;
import com.matchforecast.backendv2.models.response.accuracy.AccuracySummaryMarket;
import com.matchforecast.backendv2.models.response.accuracy.AccuracySummaryResponse;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyTotals;
import org.junit.jupiter.api.Test;

/**
 * Ana sayfa isabet şeridi ve sayfalı liste (v1'deki AccuracySummaryTests ile aynı örnekler).
 */
class AccuracySummariesTest {

    private static final LocalDate TO = LocalDate.of(2026, 12, 5);
    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-11-20T20:00:00+03:00");

    private static AccuracyTotals totals(int evaluated, int picks, Double rate) {
        return new AccuracyTotals(100, evaluated, 5, 1, 4, 55, 61.1, 0.58, picks, (int) (picks * (rate == null ? 0 : rate) / 100), rate, 64.0, 3);
    }

    private static AccuracyReportResponse report(int picks, Double rate, List<AccuracyDay> daily, List<AccuracyBucket> calibration, Object[]... markets) {
        return new AccuracyReportResponse(TO.minusDays(29), TO, totals(90, picks, rate), calibration,
            Arrays.stream(markets).map(m -> new AccuracyMarket((String) m[0], new LocalizedText((String) m[0], (String) m[0]), (Integer) m[1], 0, (Double) m[2], 60.0, null))
                .toList(),
            List.of(), List.of(), daily, List.of(), List.of());
    }

    private static AccuracyMatch match(int id, OffsetDateTime kickoff, int picks) {
        return new AccuracyMatch(id, kickoff, "Süper Lig", "A", "B", "1-0", "0-0", "Home", 55, true, picks, 0, false, null);
    }

    @Test
    void takesMostPickedMarkets() {
        AccuracySummaryResponse summary = AccuracySummaries.summarize(report(400, 66.2, List.of(), List.of(), new Object[] {"Result", 90, 61.0},
            new Object[] {"Goals", 120, 68.0}, new Object[] {"Btts", 80, 64.0}, new Object[] {"Corners", 70, 71.0}, new Object[] {"Cards", 40, 66.0},
            new Object[] {"Empty", 200, null}));

        assertThat(summary.pickHitRate()).isEqualTo(66.2);
        assertThat(summary.markets()).extracting(AccuracySummaryMarket::market).containsExactly("Goals", "Result", "Btts", "Corners", "Cards");
        // Ana sayfadaki "Tahmin türüne göre" tablosu: tahmini olan bütün türler, en çok tahmin yapılan önce.
        assertThat(summary.marketStats()).extracting(AccuracyMarket::market).containsExactly("Empty", "Goals", "Result", "Btts", "Corners", "Cards");
    }

    @Test
    void resultAccuracyNeedsEnoughEvaluatedMatchesAndFewPicksHideRate() {
        AccuracySummaryResponse summary = AccuracySummaries.summarize(report(400, 66.2, List.of(), List.of()));
        assertThat(summary.resultMatches()).isEqualTo(90);
        assertThat(summary.resultAccuracy()).isEqualTo(61.1);

        AccuracyReportResponse few = report(10, 50.0, List.of(), List.of());
        few = new AccuracyReportResponse(few.from(), few.to(), totals(AccuracySummaries.MIN_RESULT_MATCHES - 1, 10, 50.0), few.calibration(), few.markets(),
            few.byAbsences(), few.recent(), few.daily(), few.sources(), few.versions());
        assertThat(AccuracySummaries.summarize(few).resultAccuracy()).isNull();

        AccuracySummaryResponse thin = AccuracySummaries.summarize(report(AccuracySummaries.MIN_PICKS - 1, 80.0, List.of(), List.of(), new Object[] {"Result", 10, 80.0}));
        assertThat(thin.pickHitRate()).isNull();
        assertThat(thin.markets()).isEmpty();
        assertThat(thin.daily()).isNull();
    }

    @Test
    void trendFillsLast14DaysAndHidesThinDays() {
        List<AccuracyDay> daily = List.of(new AccuracyDay(TO.minusDays(20), 30, 20, 66.7), new AccuracyDay(TO.minusDays(3), 12, 9, 75.0),
            new AccuracyDay(TO, AccuracySummaries.MIN_DAY_PICKS - 1, 4, 100.0));

        List<AccuracyDay> trend = AccuracySummaries.summarize(report(400, 66.2, daily, List.of())).daily();

        assertThat(trend).hasSize(AccuracySummaries.TREND_DAYS);
        assertThat(trend.get(0).date()).isEqualTo(TO.plusDays(1L - AccuracySummaries.TREND_DAYS));
        assertThat(trend.get(trend.size() - 1).date()).isEqualTo(TO);
        assertThat(trend.stream().filter(d -> d.date().equals(TO.minusDays(3))).findFirst().orElseThrow().hitRate()).isEqualTo(75.0);
        assertThat(trend.get(trend.size() - 1).hitRate()).isNull();
        assertThat(trend.stream().filter(d -> d.hitRate() != null).count()).isEqualTo(1);
    }

    @Test
    void calibrationTakesMostPickedBucketFrom60() {
        List<AccuracyBucket> buckets = List.of(new AccuracyBucket(50, 59, 200, 110, 55.0, 55.0), new AccuracyBucket(60, 69, 90, 60, 66.7, 64.0),
            new AccuracyBucket(70, 79, 120, 86, 71.7, 74.0), new AccuracyBucket(80, 89, AccuracySummaries.MIN_BUCKET_PICKS - 1, 15, 78.9, 83.0));

        assertThat(AccuracySummaries.summarize(report(400, 66.2, List.of(), buckets)).calibration().from()).isEqualTo(70);
        assertThat(AccuracySummaries.summarize(report(400, 66.2, List.of(), List.of())).calibration()).isNull();
    }

    @Test
    void pagesWithCursorWithoutSkippingOrRepeating() {
        // 25 maç; 3. ve 4. aynı saatte başlıyor (fikstür numarası azalan sırada).
        List<AccuracyMatch> recent = IntStream.range(0, 25)
            .mapToObj(i -> match(100 - i, KICKOFF.minusHours(i == 3 ? 2 : i), 1))
            .toList();

        AccuracyRecentPageResponse first = AccuracySummaries.page(recent, null, AccuracySummaries.GUEST_RECENT_COUNT);
        AccuracyRecentPageResponse second = AccuracySummaries.page(recent, AccuracySummaries.parseCursor(first.nextCursor()), AccuracySummaries.GUEST_RECENT_COUNT);
        AccuracyRecentPageResponse third = AccuracySummaries.page(recent, AccuracySummaries.parseCursor(second.nextCursor()), AccuracySummaries.GUEST_RECENT_COUNT);

        assertThat(first.items()).hasSize(10);
        assertThat(second.items().get(0).fixtureId()).isEqualTo(90);
        assertThat(third.items()).hasSize(5);
        assertThat(third.nextCursor()).isNull();
        // Üyenin sayfası daha kısa.
        assertThat(AccuracySummaries.page(recent, null, AccuracySummaries.RECENT_COUNT).items()).hasSize(5);
        assertThat(AccuracySummaries.parseCursor("abc")).isNull();
        assertThat(AccuracySummaries.parseCursor("1_2_3")).isNull();
    }

    @Test
    void showcaseSkipsMatchesWithoutPicks() {
        List<AccuracyMatch> recent = List.of(match(3, KICKOFF, 0), match(2, KICKOFF.minusHours(1), 10));

        assertThat(AccuracySummaries.showcaseCandidate(recent).fixtureId()).isEqualTo(2);
        assertThat(AccuracySummaries.showcaseCandidate(List.of())).isNull();
    }
}