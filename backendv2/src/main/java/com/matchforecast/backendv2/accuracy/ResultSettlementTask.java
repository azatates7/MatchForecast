package com.matchforecast.backendv2.accuracy;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;

import com.matchforecast.backendv2.accuracy.FixtureResults.FixtureResult;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.jobs.BackgroundTask;
import com.matchforecast.backendv2.matches.ApiFootballClient;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;
import org.springframework.transaction.support.TransactionTemplate;

/**
 * Tahmini yapılmış ve bitmiş olması gereken maçların sonucunu toplar (match_results); v1'deki ResultSettlementWorker ile aynı kurallar.
 * - Aday: başlama saatinin üzerinden 115 dk geçmiş, Accuracy__LookbackDays'ten eski olmayan ve sonucu olmayan tahminler (en eski önce).
 * - Bir turda en fazla Accuracy__MaxRequestsPerRun istek, her istekte 20 maç.
 * - Bitmiş maç (FT / AET / PEN) skoruyla, oynanmayacak maç (PST / CANC / ABD / AWD / WO) skorsuz kaydedilir; diğerleri sonraki turda tekrar sorulur.
 * - Ertelenen maç kesin sonuç değildir: Accuracy__PostponedLookbackDays boyunca, en fazla Accuracy__PostponedRecheckHours saatte bir tekrar sorulur (created_at son kontrol anıdır).
 * - Skoru gelen ama sarı kartı henüz gelmeyen maç Accuracy__CardsLookbackDays boyunca, en fazla Accuracy__CardsRecheckHours saatte bir yeniden sorulur.
 * - İşlem kayıtlarına (forecast_requests) sonuç yazılır ve isabet önbellekleri (v1 ve v2) silinir.
 * - API-Football anahtarı yoksa iş çalışmaz.
 */
@Component
public class ResultSettlementTask implements BackgroundTask {

    static final Duration SETTLE_AFTER_KICKOFF = Duration.ofMinutes(115);
    static final int MAX_IDS_PER_REQUEST = 20;

    private static final String POSTPONED = "PST";
    private static final Set<String> FINAL = Set.of("FT", "AET", "PEN");
    private static final Set<String> VOID = Set.of(POSTPONED, "CANC", "ABD", "AWD", "WO");
    private static final List<String> V1_CACHE_KEYS = List.of(V1Keys.HOME_ACCURACY, V1Keys.HOME_ACCURACY_RECENT, V1Keys.LOGIN_SHOWCASE);
    private static final Log LOG = LogFactory.getLog(ResultSettlementTask.class);

    private static final String PENDING = """
        SELECT f.fixture_id FROM matchforecast.forecasts f
        LEFT JOIN matchforecast.match_results r ON r.fixture_id = f.fixture_id
        WHERE f.kickoff <= :settleBefore
          AND ((f.kickoff >= :lookbackFrom AND r.fixture_id IS NULL)
            OR (f.kickoff >= :postponedFrom AND r.status = 'PST' AND r.created_at <= :recheckBefore)
            OR (f.kickoff >= :cardsFrom AND r.status IN ('FT', 'AET', 'PEN') AND r.home_yellow_cards IS NULL AND r.created_at <= :cardsBefore))
        ORDER BY f.kickoff
        LIMIT :count
        """;

    // Kesin sonucu olan satır değiştirilmez; yalnızca ertelenmiş ya da kartı gelmemiş maçın satırı güncellenir.
    private static final String SAVE = """
        INSERT INTO matchforecast.match_results AS saved
            (fixture_id, status, home_goals, away_goals, half_time_home_goals, half_time_away_goals, home_yellow_cards, away_yellow_cards, created_at)
        VALUES (:fixtureId, :status, :homeGoals, :awayGoals, :halfTimeHomeGoals, :halfTimeAwayGoals, :homeYellowCards, :awayYellowCards, :now)
        ON CONFLICT (fixture_id) DO UPDATE SET status = EXCLUDED.status, home_goals = EXCLUDED.home_goals, away_goals = EXCLUDED.away_goals,
            half_time_home_goals = EXCLUDED.half_time_home_goals, half_time_away_goals = EXCLUDED.half_time_away_goals,
            home_yellow_cards = EXCLUDED.home_yellow_cards, away_yellow_cards = EXCLUDED.away_yellow_cards, created_at = EXCLUDED.created_at
        WHERE (saved.status = 'PST' AND EXCLUDED.status <> 'PST')
            OR (saved.status IN ('FT', 'AET', 'PEN') AND saved.home_yellow_cards IS NULL AND EXCLUDED.home_yellow_cards IS NOT NULL)
        """;

    private final JdbcClient jdbc;
    private final TransactionTemplate transactions;
    private final ApiFootballClient client;
    private final AccuracyService accuracy;
    private final StringRedisTemplate redis;
    private final Clock clock;
    private final boolean enabled;
    private final String v1KeyPrefix;
    private final int intervalMinutes;
    private final int maxRequestsPerRun;
    private final int lookbackDays;
    private final int postponedLookbackDays;
    private final int postponedRecheckHours;
    private final int cardsLookbackDays;
    private final int cardsRecheckHours;

    /**
     * @param jdbc JDBC istemcisi
     * @param transactions İşlem yönetimi
     * @param client API-Football istemcisi
     * @param accuracy İsabet raporları (önbellekleri silinir)
     * @param redis Redis istemcisi (v1'in isabet önbellekleri)
     * @param clock Saat
     * @param jobs İş ayarları
     * @param apiFootball API-Football ayarları
     * @param redisInstanceName V1'in Redis öneki
     * @param settlementEnabled V1'deki Accuracy:Enabled
     * @param intervalMinutes Tur aralığı (dakika, en az 5)
     * @param maxRequestsPerRun Turdaki en fazla istek
     * @param lookbackDays Sonucu olmayan maçın sorulduğu gün sayısı
     * @param postponedLookbackDays Ertelenen maçın sorulduğu gün sayısı
     * @param postponedRecheckHours Ertelenen maçın yeniden sorulma aralığı (saat)
     * @param cardsLookbackDays Kartı gelmeyen maçın sorulduğu gün sayısı
     * @param cardsRecheckHours Kartı gelmeyen maçın yeniden sorulma aralığı (saat)
     */
    public ResultSettlementTask(JdbcClient jdbc, TransactionTemplate transactions, ApiFootballClient client, AccuracyService accuracy,
                                StringRedisTemplate redis, Clock clock, JobsProperties jobs, ApiFootballProperties apiFootball,
                                @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                                @Value("${Accuracy__Enabled:true}") boolean settlementEnabled,
                                @Value("${Accuracy__IntervalMinutes:30}") int intervalMinutes,
                                @Value("${Accuracy__MaxRequestsPerRun:3}") int maxRequestsPerRun,
                                @Value("${Accuracy__LookbackDays:7}") int lookbackDays,
                                @Value("${Accuracy__PostponedLookbackDays:120}") int postponedLookbackDays,
                                @Value("${Accuracy__PostponedRecheckHours:12}") int postponedRecheckHours,
                                @Value("${Accuracy__CardsLookbackDays:3}") int cardsLookbackDays,
                                @Value("${Accuracy__CardsRecheckHours:1}") int cardsRecheckHours) {
        this.jdbc = jdbc;
        this.transactions = transactions;
        this.client = client;
        this.accuracy = accuracy;
        this.redis = redis;
        this.clock = clock;
        this.enabled = jobs.resultSettlement() && settlementEnabled && apiFootball.apiKey() != null && !apiFootball.apiKey().isBlank();
        this.v1KeyPrefix = redisInstanceName;
        this.intervalMinutes = Math.max(5, intervalMinutes);
        this.maxRequestsPerRun = Math.max(1, maxRequestsPerRun);
        this.lookbackDays = Math.max(1, lookbackDays);
        this.postponedLookbackDays = Math.max(this.lookbackDays, postponedLookbackDays);
        this.postponedRecheckHours = Math.max(1, postponedRecheckHours);
        this.cardsLookbackDays = Math.max(0, cardsLookbackDays);
        this.cardsRecheckHours = Math.max(1, cardsRecheckHours);
    }

    @Override
    public String name() {
        return "result-settlement";
    }

    @Override
    public boolean enabled() {
        return enabled;
    }

    @Override
    public Duration startDelay() {
        return Duration.ofMinutes(2);
    }

    @Override
    public Duration interval() {
        return Duration.ofMinutes(intervalMinutes);
    }

    @Override
    public void runOnce() {
        int saved = 0;
        List<Integer> pending = pending(OffsetDateTime.now(clock));
        try {
            for (int from = 0; from < pending.size(); from += MAX_IDS_PER_REQUEST) {
                List<Integer> batch = pending.subList(from, Math.min(pending.size(), from + MAX_IDS_PER_REQUEST));
                List<FixtureResult> results = FixtureResults.parse(client.results(batch));
                // Her istekten sonra kaydedilir: sonraki istek kotaya takılırsa alınan sonuçlar kaybolmasın.
                Integer count = transactions.execute(status -> save(batch, results));
                saved += count == null ? 0 : count;
            }
        } finally {
            if (saved > 0) {
                evictAccuracy();
            }

            if (!pending.isEmpty()) {
                LOG.info("Result settlement: " + pending.size() + " matches asked, " + saved + " results saved.");
            }
        }
    }

    private List<Integer> pending(OffsetDateTime now) {
        return jdbc.sql(PENDING)
            .param("settleBefore", now.minus(SETTLE_AFTER_KICKOFF))
            .param("lookbackFrom", now.minusDays(lookbackDays))
            .param("postponedFrom", now.minusDays(postponedLookbackDays))
            .param("recheckBefore", now.minusHours(postponedRecheckHours))
            .param("cardsFrom", now.minusDays(cardsLookbackDays))
            .param("cardsBefore", now.minusHours(cardsRecheckHours))
            .param("count", maxRequestsPerRun * MAX_IDS_PER_REQUEST)
            .query(Integer.class)
            .list();
    }

    /**
     * @param batch Sorulan maçlar
     * @param results Gelen sonuçlar
     * @return Kaydedilen sonuç sayısı
     */
    private int save(List<Integer> batch, List<FixtureResult> results) {
        OffsetDateTime now = OffsetDateTime.now(clock);
        List<Integer> waiting = new ArrayList<>(batch);
        int saved = 0;
        for (FixtureResult result : results) {
            boolean played = FINAL.contains(result.status()) && result.homeGoals() != null && result.awayGoals() != null;
            if (!batch.contains(result.fixtureId()) || (!played && !VOID.contains(result.status()))) {
                continue;
            }

            int rows = jdbc.sql(SAVE)
                .param("fixtureId", result.fixtureId())
                .param("status", result.status())
                .param("homeGoals", played ? result.homeGoals() : null)
                .param("awayGoals", played ? result.awayGoals() : null)
                .param("halfTimeHomeGoals", played ? result.halfTimeHomeGoals() : null)
                .param("halfTimeAwayGoals", played ? result.halfTimeAwayGoals() : null)
                .param("homeYellowCards", played ? result.homeYellowCards() : null)
                .param("awayYellowCards", played ? result.awayYellowCards() : null)
                .param("now", now)
                .update();
            if (rows == 0) {
                continue;
            }

            // Biten maçta "ev-dep", iptal / ertelemede durum kodu; ertelenip sonradan oynanan maçta "PST" yerine skor yazılır.
            jdbc.sql("""
                    UPDATE matchforecast.forecast_requests SET match_result_score = :score
                    WHERE fixture_id = :fixtureId AND (match_result_score IS NULL OR match_result_score = 'PST')
                    """)
                .param("score", played ? result.homeGoals() + "-" + result.awayGoals() : result.status())
                .param("fixtureId", result.fixtureId())
                .update();
            waiting.remove(Integer.valueOf(result.fixtureId()));
            saved++;
        }

        // Hâlâ ertelenmiş ya da kartı gelmemiş maçın son kontrol anı yazılır: süre dolmadan tekrar sorulmaz.
        if (!waiting.isEmpty()) {
            jdbc.sql("UPDATE matchforecast.match_results SET created_at = :now WHERE fixture_id IN (:ids) AND (status = 'PST' OR home_yellow_cards IS NULL)")
                .param("now", now)
                .param("ids", waiting)
                .update();
        }

        return saved;
    }

    private void evictAccuracy() {
        accuracy.evict();
        try {
            redis.delete(V1_CACHE_KEYS.stream().map(key -> v1KeyPrefix + key).toList());
        } catch (DataAccessException ex) {
            LOG.warn("V1 accuracy cache could not be cleared; it expires within an hour: " + ex.getMessage());
        }
    }
}
