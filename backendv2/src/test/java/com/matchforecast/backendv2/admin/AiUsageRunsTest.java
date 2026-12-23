package com.matchforecast.backendv2.admin;

import static org.assertj.core.api.Assertions.assertThat;

import java.math.BigDecimal;
import java.time.Duration;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.ZoneOffset;
import java.util.List;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.admin.AiUsageRuns.Row;
import com.matchforecast.backendv2.models.response.admin.AiUsageDaily;
import com.matchforecast.backendv2.models.response.admin.AiUsageRun;
import com.matchforecast.backendv2.models.response.admin.AiUsageTotals;
import org.assertj.core.groups.Tuple;
import org.junit.jupiter.api.Test;

/**
 * AI çağrılarının zaman aralıklı çalışmalara toplanması ve rapor toplamları (v1'deki AiUsageRunsTests ile aynı örnekler).
 */
class AiUsageRunsTest {

    private static final Duration GAP = Duration.ofMinutes(10);
    private static final LocalDateTime DAY = LocalDateTime.of(2026, 12, 13, 2, 0, 0);

    // at: çağrının bittiği an; seconds: süresi.
    private static Row row(LocalDateTime at, int fixtureId, String purpose, String model, boolean success, int seconds) {
        return new Row(at, fixtureId, purpose, "Gemini", model, success, 100, 50, "Absences".equals(purpose) ? 1 : 0, seconds * 1000,
            new BigDecimal("0.01"));
    }

    private static Row row(LocalDateTime at, int fixtureId) {
        return row(at, fixtureId, "Forecast", "m", true, 10);
    }

    @Test
    void groupsConsecutiveCallsIntoOneBatchWithTimeRange() {
        List<Row> rows = List.of(row(DAY.plusSeconds(10), 1), row(DAY.plusSeconds(25), 2), row(DAY.plusSeconds(40), 3, "Forecast", "m", false, 10));

        List<AiUsageRun> runs = AiUsageRuns.build(rows, GAP, 100);

        assertThat(runs).hasSize(1);
        AiUsageRun run = runs.get(0);
        assertThat(run.calls()).isEqualTo(3);
        assertThat(run.failures()).isEqualTo(1);
        assertThat(run.fixtures()).isEqualTo(2); // Tahmini üretilemeyen maç sayılmaz
        assertThat(run.inputTokens()).isEqualTo(300);
        assertThat(run.estimatedCostUsd()).isEqualByComparingTo("0.03");
        assertThat(run.start().toLocalDateTime()).isEqualTo(DAY);
        assertThat(run.end().toLocalDateTime()).isEqualTo(DAY.plusSeconds(40));
        assertThat(run.elapsedMs()).isEqualTo(40_000);
        assertThat(run.start().getOffset()).isEqualTo(ZoneOffset.ofHours(3));
    }

    @Test
    void countsEachForecastMatchOnceInTheRunOfItsLastForecast() {
        // Gece iki maç; 1 numaralı maç maçtan birkaç saat önce yeniden üretilir, son deneme ise başarısızdır.
        List<Row> rows = List.of(row(DAY, 1), row(DAY.plusSeconds(20), 2), row(DAY.plusHours(15), 1), row(DAY.plusHours(16), 1, "Forecast", "m", false, 10));

        assertThat(AiUsageRuns.build(rows, GAP, 100)).extracting(AiUsageRun::calls, AiUsageRun::fixtures)
            .containsExactly(Tuple.tuple(1, 0), Tuple.tuple(1, 1), Tuple.tuple(2, 1));
        assertThat(AiUsageReport.totals(rows).forecastFixtures()).isEqualTo(2);
        assertThat(AiUsageReport.daily(rows)).extracting(AiUsageDaily::calls, AiUsageDaily::fixtures).containsExactly(Tuple.tuple(4, 2));
    }

    @Test
    void splitsBatchWhenGapExceedsLimitAndKeepsSingleCallsSeparate() {
        List<Row> rows = List.of(row(DAY.plusSeconds(10), 1), row(DAY.plusSeconds(30), 2), row(DAY.plusMinutes(30), 3),
            row(DAY.plusMinutes(30).plusSeconds(20), 4), row(DAY.plusHours(12), 5));

        // En yeni önce: tekil, ikinci parça, ilk parça.
        assertThat(AiUsageRuns.build(rows, GAP, 100)).extracting(AiUsageRun::calls).containsExactly(1, 2, 2);
    }

    @Test
    void keepsParallelCallsTogetherAndSeparatesPurposeAndModel() {
        List<Row> rows = List.of(row(DAY.plusSeconds(20), 1, "Forecast", "m", true, 20), row(DAY.plusSeconds(25), 2, "Forecast", "m", true, 20),
            row(DAY.plusSeconds(30), 3, "Absences", "m", true, 10), row(DAY.plusSeconds(31), 4, "Forecast", "other", true, 10));

        List<AiUsageRun> runs = AiUsageRuns.build(rows, GAP, 100);

        assertThat(runs).hasSize(3);
        assertThat(runs.stream().filter(r -> r.purpose().equals("Forecast") && r.model().equals("m")).findFirst().orElseThrow().calls()).isEqualTo(2);
        assertThat(runs.stream().filter(r -> r.purpose().equals("Absences")).findFirst().orElseThrow().searchQueries()).isEqualTo(1);
    }

    @Test
    void limitsRowsNewestFirst() {
        List<Row> rows = IntStream.range(0, 5).mapToObj(i -> row(DAY.plusHours(i * 2L), i)).toList();

        List<AiUsageRun> runs = AiUsageRuns.build(rows, GAP, 2);

        assertThat(runs).hasSize(2);
        assertThat(runs.get(0).end()).isAfter(runs.get(1).end());
        assertThat(runs.get(0).end().toLocalDateTime()).isEqualTo(DAY.plusHours(8));
    }

    @Test
    void dailyGroupsByDayPurposeAndModelNewestDayFirstAndTotalsCoverAllRows() {
        List<Row> rows = List.of(row(DAY, 1), row(DAY.plusMinutes(1), 2, "Forecast", "m", false, 20), row(DAY.minusDays(1), 3),
            row(DAY.plusMinutes(2), 4, "Absences", "m", true, 10));

        List<AiUsageDaily> daily = AiUsageReport.daily(rows);
        AiUsageTotals totals = AiUsageReport.totals(rows);

        assertThat(daily).extracting(AiUsageDaily::date, AiUsageDaily::purpose, AiUsageDaily::calls)
            .containsExactly(
                Tuple.tuple(LocalDate.of(2026, 12, 13), "Absences", 1),
                Tuple.tuple(LocalDate.of(2026, 12, 13), "Forecast", 2),
                Tuple.tuple(LocalDate.of(2026, 12, 12), "Forecast", 1));
        assertThat(daily.get(1).failures()).isEqualTo(1);
        assertThat(totals.calls()).isEqualTo(4);
        assertThat(totals.failures()).isEqualTo(1);
        assertThat(totals.estimatedCostUsd()).isEqualByComparingTo("0.04");
        // (10 + 20 + 10 + 10) / 4 = 12,5 sn => tam sayıya kesilir
        assertThat(totals.averageDurationMs()).isEqualTo(12_500);
        assertThat(totals.searchQueries()).isEqualTo(1);
    }

    // "Bana Sor": genel sorunun maçı yoktur (0), maç sayısına girmez.
    @Test
    void doesNotCountQuestionsWithoutAMatch() {
        List<Row> rows = List.of(row(DAY, 0, "Ask", "m", true, 10), row(DAY.plusSeconds(20), 7, "Ask", "m", true, 10));

        assertThat(AiUsageRuns.build(rows, GAP, 100)).singleElement().satisfies(run -> {
            assertThat(run.calls()).isEqualTo(2);
            assertThat(run.fixtures()).isEqualTo(1);
        });
    }
}
