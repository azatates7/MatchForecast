package com.matchforecast.backendv2.accuracy;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.accuracy.AccuracyReport.Forecast;
import com.matchforecast.backendv2.accuracy.AccuracyReport.MatchResult;
import com.matchforecast.backendv2.forecasts.ForecastSettlement;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyBucket;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyGroup;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyMarket;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyMatch;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyReportResponse;
import com.matchforecast.backendv2.models.response.accuracy.AccuracySource;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyTopPick;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyTotals;
import com.matchforecast.backendv2.models.response.accuracy.AccuracyVersion;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import tools.jackson.databind.json.JsonMapper;

/**
 * İsabet raporu hesabı (v1'deki AccuracyTests'in rapor testleriyle aynı örnekler).
 */
class AccuracyReportTest {

    private static final JsonMapper JSON = JsonMapper.builder().build();
    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-11-20T20:00:00+03:00");
    private static final LocalDate FROM = LocalDate.of(2026, 11, 1);
    private static final LocalDate TO = LocalDate.of(2026, 11, 30);

    private static List<Map<String, Object>> picks(Object[]... picks) {
        List<Map<String, Object>> list = new ArrayList<>();
        for (int i = 0; i < picks.length; i++) {
            list.add(Map.of("rank", i + 1, "market", picks[i][0], "selection", picks[i][1], "confidence", picks[i][2]));
        }

        return list;
    }

    // ForecastStore'un yazdığı biçim (camelCase JSON); rapor yalnızca outcomes / predictions / absences.state / market / version okur.
    private static Forecast forecast(int id, int home, int draw, int away, String absences, boolean generatedAfterKickoff, Object[]... picks) {
        Map<String, Object> json = new LinkedHashMap<>();
        json.put("outcomes", Map.of("home", home, "draw", draw, "away", away, "bttsYes", 50));
        json.put("predictions", picks(picks));
        json.put("absences", absences == null ? null : Map.of("state", absences));
        OffsetDateTime kickoff = KICKOFF.plusHours(id);

        return new Forecast(id, kickoff, "Süper Lig", "Ev" + id, "Dep" + id, generatedAfterKickoff ? kickoff.plusMinutes(30) : kickoff.minusHours(3),
            JSON.writeValueAsString(json));
    }

    private static MatchResult result(int home, int away, Integer htHome, Integer htAway) {
        return new MatchResult("FT", new ForecastSettlement.Result(home, away, htHome, htAway, null, null));
    }

    @Test
    void computesResultAccuracyBrierCalibrationAndAbsenceGroups() {
        List<Forecast> forecasts = List.of(
            // 1) Ev %60 => 2-1 tuttu; 2 seçenekten 1'i tuttu, sarı kart karar verilemez; eksik listesiyle üretildi.
            forecast(1, 60, 25, 15, "Ready", false, new Object[] {"Match Winner", "Home", 60}, new Object[] {"Goals Over/Under", "Under 2.5", 72},
                new Object[] {"Yellow Cards Over/Under", "Over 3.5", 66}),
            // 2) Deplasman %50 => 1-1 tutmadı; KG Var tuttu; eksik listesi yoktu.
            forecast(2, 20, 30, 50, "Unavailable", false, new Object[] {"Both Teams Score", "Yes", 64}),
            forecast(3, 40, 30, 30, null, false),
            forecast(4, 40, 30, 30, null, false),
            forecast(5, 40, 30, 30, null, true));
        Map<Integer, MatchResult> results = new HashMap<>();
        results.put(1, result(2, 1, 1, 0));
        results.put(2, result(1, 1, 0, 0));
        results.put(4, new MatchResult("PST", new ForecastSettlement.Result(null, null, null, null, null, null)));
        results.put(5, result(0, 0, 0, 0));

        AccuracyReportResponse report = AccuracyReport.build(forecasts, results, FROM, TO, AccuracyReport.RECENT_COUNT);

        AccuracyTotals t = report.totals();
        assertThat(List.of(t.forecasts(), t.evaluated(), t.pending(), t.voided(), t.excluded())).containsExactly(5, 3, 1, 1, 0);
        assertThat(t.resultHits()).isEqualTo(1);
        assertThat(t.resultAccuracy()).isEqualTo(33.3);
        // Brier: (0.4² + 0.25² + 0.15²) = 0.245, (0.2² + 0.7² + 0.5²) = 0.78 ve (0.4² + 0.7² + 0.3²) = 0.74 => ortalama 0.588
        assertThat(t.brierScore()).isBetween(0.588, 0.589);
        assertThat(List.of(t.picks(), t.pickHits(), t.unsettledPicks())).containsExactly(3, 2, 1);
        assertThat(t.pickHitRate()).isEqualTo(66.7);

        // 60 ve 64 aynı aralıkta (ikisi de tuttu), 72 tutmadı (2-1 = 3 gol).
        AccuracyBucket b60 = report.calibration().stream().filter(b -> b.from() == 60).findFirst().orElseThrow();
        assertThat(List.of(b60.picks(), b60.hits())).containsExactly(2, 2);
        assertThat(b60.hitRate()).isEqualTo(100.0);
        AccuracyBucket b70 = report.calibration().stream().filter(b -> b.from() == 70).findFirst().orElseThrow();
        assertThat(b70.hitRate()).isEqualTo(0.0);

        AccuracyGroup with = report.byAbsences().get(0);
        assertThat(with.key()).isEqualTo("WithAbsences");
        assertThat(List.of(with.matches(), with.resultHits())).containsExactly(1, 1);
        assertThat(report.byAbsences().get(1).resultAccuracy()).isEqualTo(0.0);

        // En yeni önce; maç başladıktan sonra üretilen (5) de listede ve toplamda.
        assertThat(report.recent()).extracting(AccuracyMatch::fixtureId).containsExactly(5, 2, 1);
        AccuracyMatch first = report.recent().get(2);
        assertThat(List.of(first.score(), first.halfTimeScore(), first.predictedResult())).containsExactly("2-1", "1-0", "Home");
        assertThat(first.resultHit()).isTrue();
        assertThat(report.markets().stream().filter(m -> m.market().equals("Match Winner")).findFirst().orElseThrow().label().tr())
            .isEqualTo("Maç sonucu");

        // İlk iki maç aynı gün (20 Kasım, İstanbul): günlük satır seçilmiş tahminlerin toplamı. 5. maç ertesi gün, seçilmiş tahmini yok.
        assertThat(report.daily()).hasSize(2);
        assertThat(report.daily().get(0).date()).isEqualTo(LocalDate.of(2026, 11, 20));
        assertThat(report.daily().get(0).hitRate()).isEqualTo(66.7);
    }

    @Test
    void settledPicksUseRawConfidenceAndSkipUnusableForecasts() {
        String json = "{\"outcomes\":{\"home\":50,\"draw\":30,\"away\":20},\"predictions\":["
            + "{\"market\":\"Match Winner\",\"selection\":\"Home\",\"confidence\":60,\"rawConfidence\":55},"
            + "{\"market\":\"Match Winner\",\"selection\":\"Away\",\"confidence\":52}]}";
        OffsetDateTime kickoff = OffsetDateTime.parse("2026-12-10T19:00:00+03:00");
        Forecast played = new Forecast(1, kickoff, "Süper Lig", "A", "B", kickoff.minusHours(3), json);
        Forecast late = new Forecast(2, kickoff, "Süper Lig", "A", "B", kickoff.plusMinutes(5), json);
        Forecast postponed = new Forecast(3, kickoff, "Süper Lig", "A", "B", kickoff.minusHours(3), json);
        MatchResult homeWin = new MatchResult("FT", new ForecastSettlement.Result(2, 0, 1, 0, null, null));
        MatchResult notPlayed = new MatchResult("PST", new ForecastSettlement.Result(null, null, null, null, null, null));

        assertThat(AccuracyReport.settledPicks(List.of(played, late, postponed), Map.of(1, homeWin, 2, homeWin, 3, notPlayed)))
            .containsExactly(new AccuracyReport.SettledPick("Match Winner", 55, true), new AccuracyReport.SettledPick("Match Winner", 52, false));
    }

    @Test
    void ignoresPicksBelowFiftyPercent() {
        // 2-1: KG Var (%45) tutardı ama %50'nin altında olduğu için hiçbir hesaba girmez; Ev (%60) girer.
        AccuracyReportResponse report = AccuracyReport.build(
            List.of(forecast(1, 60, 25, 15, null, false, new Object[] {"Match Winner", "Home", 60}, new Object[] {"Both Teams Score", "Yes", 45})),
            Map.of(1, result(2, 1, null, null)), FROM, TO, AccuracyReport.RECENT_COUNT);

        assertThat(List.of(report.totals().picks(), report.totals().pickHits(), report.totals().unsettledPicks())).containsExactly(1, 1, 0);
        assertThat(report.calibration()).noneMatch(b -> b.from() < 50);
        assertThat(report.markets()).extracting(AccuracyMarket::market).containsExactly("Match Winner");
    }

    @Test
    void reportsMarketBrierSourceComparisonAndVersions() {
        List<Forecast> forecasts = List.of(
            // 2-1: 3 gol, tuttu
            withMarket(1, null, 40, 60, new Object[] {"Goals Over/Under", "Over 2.5", 80}),
            // 1-0: tutmadı
            withMarket(2, "v2+cal", 70, 50, new Object[] {"Goals Over/Under", "Over 2.5", 60}));

        AccuracyReportResponse report = AccuracyReport.build(forecasts, Map.of(1, result(2, 1, null, null), 2, result(1, 0, null, null)), FROM, TO,
            AccuracyReport.RECENT_COUNT);

        // (0,8 − 1)² = 0,04 ve (0,6 − 0)² = 0,36 => ortalama 0,2
        assertThat(report.markets().get(0).brier()).isEqualTo(0.2);
        AccuracySource over = report.sources().stream().filter(s -> s.key().equals("over25")).findFirst().orElseThrow();
        assertThat(over.matches()).isEqualTo(2);
        assertThat(over.model()).isEqualTo(0.425);
        assertThat(over.market()).isEqualTo(0.205);
        assertThat(report.sources()).anyMatch(s -> s.key().equals("result"));
        assertThat(report.versions()).extracting(AccuracyVersion::version).containsExactlyInAnyOrder("legacy", "v2+cal");
    }

    private static Forecast withMarket(int id, String version, int over25Model, int over25Market, Object[]... picks) {
        Map<String, Object> json = new LinkedHashMap<>();
        json.put("outcomes", Map.of("home", 50, "draw", 30, "away", 20));
        json.put("predictions", picks(picks));
        json.put("market", Map.of("lines", List.of(
            Map.of("key", "home", "model", 50, "market", 60, "blended", 55),
            Map.of("key", "draw", "model", 30, "market", 25, "blended", 28),
            Map.of("key", "away", "model", 20, "market", 15, "blended", 17),
            Map.of("key", "over25", "model", over25Model, "market", over25Market, "blended", (over25Model + over25Market) / 2))));
        json.put("version", version);

        return new Forecast(id, KICKOFF.plusHours(id), "Süper Lig", "Ev" + id, "Dep" + id, KICKOFF.plusHours(id - 3L), JSON.writeValueAsString(json));
    }

    /**
     * Öne çıkan tahmin listenin ilkidir; sonucu belirlenemiyorsa ya da adı kayıtlı değilse boş kalır.
     */
    @ParameterizedTest
    @CsvSource(delimiter = '|', nullValues = "null", value = {
        "[{'label':{'tr':'a','en':'b'},'market':'Goals Over/Under','selection':'Over 2.5','confidence':68},{'label':{'tr':'x','en':'x'},'market':'Match Winner','selection':'Away','confidence':60}] | true",
        "[{'label':{'tr':'a','en':'b'},'market':'Goals Over/Under','selection':'Over 3.5','confidence':68}] | false",
        "[{'label':{'tr':'?','en':'?'},'market':'Unknown','selection':'Over 3.5','confidence':68}] | null",
        "[{'market':'Goals Over/Under','selection':'Over 2.5','confidence':68}] | null",
        "[] | null"}, quoteCharacter = '`')
    void topPickIsTheFirstPredictionWithItsResult(String predictions, Boolean hit) {
        String json = "{\"outcomes\":{\"home\":50,\"draw\":25,\"away\":25},\"predictions\":" + predictions.replace('\'', '"') + "}";
        Forecast forecast = new Forecast(1, KICKOFF, "Süper Lig", "Muş Sport Klübü", "B", KICKOFF.minusHours(2), json);

        AccuracyMatch match = AccuracyReport.build(List.of(forecast), Map.of(1, result(2, 1, null, null)), FROM, TO, AccuracyReport.RECENT_COUNT)
            .recent().get(0);

        assertThat(match.homeTeam()).isEqualTo("Muş Spor Kulübü");
        assertThat(match.topPick()).isEqualTo(hit == null ? null : new AccuracyTopPick(new LocalizedText("a", "b"), 68, hit));
    }
}
