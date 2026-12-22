package com.matchforecast.backendv2.accuracy;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;

import com.matchforecast.backendv2.accuracy.AccuracyReport.Forecast;
import com.matchforecast.backendv2.accuracy.AccuracyReport.Match;
import com.matchforecast.backendv2.accuracy.AccuracyReport.MatchResult;
import com.matchforecast.backendv2.accuracy.AccuracyReport.Report;
import com.matchforecast.backendv2.accuracy.AccuracyReport.SettledPick;
import com.matchforecast.backendv2.accuracy.AccuracySummaries.Cursor;
import com.matchforecast.backendv2.accuracy.AccuracySummaries.RecentPage;
import com.matchforecast.backendv2.accuracy.AccuracySummaries.Summary;
import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.forecasts.ForecastReader;
import com.matchforecast.backendv2.forecasts.ForecastSettlement;
import com.matchforecast.backendv2.matches.MatchProvider;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * İsabet raporları: yönetim raporu (accuracy.view), ana sayfa şeridi ve sayfalı maç listesi (giriş yapmış herkes), giriş ekranı vitrini (girişsiz); v1'deki AccuracyController ve AccuracySummaryController.
 * Özet, liste ve vitrin v2 önbelleğinde 1 saat tutulur (her sayfa açılışında 30 günlük tahminler okunmasın). Sonuçları v2 topluyorsa (ResultSettlementTask) yeni sonuçta önbellek hemen silinir; v1 topluyorsa en geç 1 saatte yenilenir.
 */
@Service
public class AccuracyService {

    public static final int MAX_DAYS = 180;
    private static final Duration CACHE_TTL = Duration.ofHours(1);
    private static final String SUMMARY_KEY = "accuracy:summary:v2";
    private static final String RECENT_KEY = "accuracy:recent:v2";
    private static final String SHOWCASE_KEY = "accuracy:showcase:v1";

    private final JdbcClient jdbc;
    private final V2Cache cache;
    private final ForecastReader forecasts;
    private final Clock clock;

    /**
     * Giriş ekranının sol bölümü; v1'deki LoginShowcaseResponse.
     *
     * @param days Dönem
     * @param picks Seçilmiş tahmin
     * @param pickHitRate İsabet; örnek azsa null (kart gösterilmez)
     * @param lastMatch Son değerlendirilen maç ve tahmininin sonucu; yoksa null
     */
    public record Showcase(int days, int picks, Double pickHitRate, ShowcaseMatch lastMatch) {
    }

    /**
     * @param fixtureId Maç numarası
     * @param kickoff Başlama zamanı
     * @param league Lig
     * @param homeTeam Ev sahibi
     * @param awayTeam Deplasman
     * @param settlement Maç sayfasındaki "Tahmin nasıl sonuçlandı ?" ile aynı
     */
    public record ShowcaseMatch(int fixtureId, OffsetDateTime kickoff, String league, String homeTeam, String awayTeam,
                                ForecastSettlement.Response settlement) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param cache V2 önbelleği
     * @param forecasts Kayıtlı tahmin ve maç sonucu okuyucu (vitrin)
     * @param clock Saat
     */
    public AccuracyService(JdbcClient jdbc, V2Cache cache, ForecastReader forecasts, Clock clock) {
        this.jdbc = jdbc;
        this.cache = cache;
        this.forecasts = forecasts;
        this.clock = clock;
    }

    /**
     * Son {days} günde (bugün dahil, başlama saatine göre) başlamış maçların raporu.
     *
     * @param days 1–180 arasına sıkıştırılır
     * @param recentCount Recent listesinin uzunluğu
     * @return Rapor
     */
    public Report report(int days, int recentCount) {
        int clamped = Math.max(1, Math.min(MAX_DAYS, days));
        OffsetDateTime now = OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
        LocalDate to = now.toLocalDate();
        LocalDate from = to.minusDays(clamped - 1L);

        Rows rows = rows(from.atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime(), now);

        return AccuracyReport.build(rows.forecasts(), rows.results(), from, to, recentCount);
    }

    /**
     * Son günlerin sonucu belli seçilmiş tahminleri (kalibrasyon girdisi, ForecastCalibrationStore).
     *
     * @param days Şu andan geriye gün
     * @return Seçilmiş tahminler
     */
    public List<SettledPick> settledPicks(int days) {
        OffsetDateTime now = OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
        Rows rows = rows(now.minusDays(days), now);

        return AccuracyReport.settledPicks(rows.forecasts(), rows.results());
    }

    /**
     * @param forecasts Tahminler
     * @param results Maç sonuçları (fikstür numarasına göre)
     */
    private record Rows(List<Forecast> forecasts, Map<Integer, MatchResult> results) {
    }

    private Rows rows(OffsetDateTime from, OffsetDateTime now) {
        List<Forecast> rows = jdbc.sql("""
                select fixture_id, kickoff, league, home_team, away_team, generated_at, result_json::text as result_json
                from matchforecast.forecasts where kickoff >= :from and kickoff <= :now
                """)
            .param("from", from)
            .param("now", now)
            .query((rs, row) -> new Forecast(rs.getInt("fixture_id"), rs.getObject("kickoff", OffsetDateTime.class), rs.getString("league"),
                rs.getString("home_team"), rs.getString("away_team"), rs.getObject("generated_at", OffsetDateTime.class), rs.getString("result_json")))
            .list();

        Map<Integer, MatchResult> results = new HashMap<>();
        if (!rows.isEmpty()) {
            jdbc.sql("""
                    select fixture_id, status, home_goals, away_goals, half_time_home_goals, half_time_away_goals, home_yellow_cards, away_yellow_cards
                    from matchforecast.match_results where fixture_id in (:ids)
                    """)
                .param("ids", rows.stream().map(Forecast::fixtureId).toList())
                .query((rs, row) -> Map.entry(rs.getInt("fixture_id"), new MatchResult(rs.getString("status"), new ForecastSettlement.Result(
                    (Integer) rs.getObject("home_goals"), (Integer) rs.getObject("away_goals"), (Integer) rs.getObject("half_time_home_goals"),
                    (Integer) rs.getObject("half_time_away_goals"), (Integer) rs.getObject("home_yellow_cards"),
                    (Integer) rs.getObject("away_yellow_cards")))))
                .list()
                .forEach(entry -> results.put(entry.getKey(), entry.getValue()));
        }

        return new Rows(rows, results);
    }

    /**
     * @return Ana sayfa isabet şeridi (önbellekten; yoksa hesaplanır ve liste ile birlikte yazılır)
     */
    public Summary summary() {
        Optional<Summary> cached = cache.get(SUMMARY_KEY, Summary.class);
        if (cached.isPresent()) {
            return cached.get();
        }

        Report report = report(AccuracySummaries.DAYS, Integer.MAX_VALUE);
        Summary summary = AccuracySummaries.summarize(report);
        cache.set(SUMMARY_KEY, summary, CACHE_TTL);
        cache.set(RECENT_KEY, report.recent().toArray(Match[]::new), CACHE_TTL);

        return summary;
    }

    /**
     * @param guest Misafir mi (listesi daha uzun)
     * @return İsteyene göre ana sayfa isabet şeridi
     */
    public Summary summary(boolean guest) {
        return guest ? summary().withRecent(recent(null, true)) : summary();
    }

    /**
     * @param before İmleçten sonraki sayfa; null ise ilk sayfa
     * @param guest Misafir mi (sayfası daha uzun)
     * @return Sayfa
     */
    public RecentPage recent(Cursor before, boolean guest) {
        List<Match> recent = cache.get(RECENT_KEY, Match[].class).map(List::of).orElse(null);
        if (recent == null) {
            recent = report(AccuracySummaries.DAYS, Integer.MAX_VALUE).recent();
            cache.set(RECENT_KEY, recent.toArray(Match[]::new), CACHE_TTL);
        }

        return AccuracySummaries.page(recent, before, guest ? AccuracySummaries.GUEST_RECENT_COUNT : AccuracySummaries.RECENT_COUNT);
    }

    /**
     * Giriş ekranı: 30 günlük isabet ve son değerlendirilen maçın tahmin sonucu. Tahmin sonucu okunamazsa lastMatch null.
     *
     * @return Vitrin
     */
    public Showcase showcase() {
        Optional<Showcase> cached = cache.get(SHOWCASE_KEY, Showcase.class);
        if (cached.isPresent()) {
            return cached.get();
        }

        Summary summary = summary();
        ShowcaseMatch last = null;
        Match candidate = AccuracySummaries.showcaseCandidate(summary.recent());
        if (candidate != null) {
            ForecastSettlement.Response settlement = settlement(candidate.fixtureId());
            if (settlement != null && !settlement.picks().isEmpty()) {
                last = new ShowcaseMatch(candidate.fixtureId(), candidate.kickoff(), candidate.league(), candidate.homeTeam(), candidate.awayTeam(),
                    settlement);
            }
        }

        Showcase showcase = new Showcase(summary.days(), summary.picks(), summary.pickHitRate(), last);
        cache.set(SHOWCASE_KEY, showcase, CACHE_TTL);

        return showcase;
    }

    /**
     * @param fixtureId Maç numarası
     * @return Kayıtlı tahminin sonucu; tahmin ya da sonuç yoksa veya okunamazsa null (vitrin yalnızca isabet kartını gösterir)
     */
    private ForecastSettlement.Response settlement(int fixtureId) {
        try {
            return forecasts.storedForecast(fixtureId)
                .flatMap(stored -> forecasts.matchResult(fixtureId).map(result -> ForecastSettlement.build(stored, result)))
                .orElse(null);
        } catch (RuntimeException ex) {
            return null;
        }
    }

    /**
     * Yeni sonuç kaydedilince önbellekteki özet, liste ve vitrin silinir; ekranlar 1 saat beklemez.
     */
    public void evict() {
        cache.delete(SUMMARY_KEY);
        cache.delete(RECENT_KEY);
        cache.delete(SHOWCASE_KEY);
    }
}
