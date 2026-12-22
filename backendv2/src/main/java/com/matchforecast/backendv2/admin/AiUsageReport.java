package com.matchforecast.backendv2.admin;

import java.math.BigDecimal;
import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;

import com.matchforecast.backendv2.admin.AiUsageRuns.Row;
import com.matchforecast.backendv2.admin.AiUsageRuns.RunView;
import com.matchforecast.backendv2.matches.MatchProvider;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import tools.jackson.databind.json.JsonMapper;

/**
 * AI kullanım ve tahmini maliyet raporu (admin paneli => AI kullanımı); v1'deki AiUsageController ile aynı gövde.
 * AI çağrıları (ai_usages) ve API-Football istekleri (api_football_requests) v1 ve v2'nin ortak tablolarıdır; rapor iki sürümün kullanımını birlikte gösterir.
 * Gruplama bellekte yapılır: zamanlar İstanbul saatine dönüştürülerek okunur, gün sınırı DB'deki UTC'ye göre kaymaz. Satır sayısı küçüktür (günde birkaç yüz çağrı, en fazla 90 gün).
 */
@Service
public class AiUsageReport {

    public static final int MAX_DAYS = 90;
    // Aynı türdeki çağrılar arası bu süreyi aşan boşluk yeni bir çalışma (satır) başlatır; en çok bu kadar çalışma listelenir (toplamlar etkilenmez).
    static final Duration RUN_GAP = Duration.ofMinutes(10);
    static final int MAX_RUNS = 300;
    private static final int RECENT_REQUESTS = 50;
    private static final Log LOG = LogFactory.getLog(AiUsageReport.class);

    private final JdbcClient jdbc;
    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final Clock clock;
    private final String quotaKey;
    private final int monthlySearchLimit;
    private final int freeSearchesPerMonth;

    /**
     * @param from Dönemin ilk günü
     * @param to Dönemin son günü (bugün)
     * @param totals Dönem toplamları
     * @param daily Güne, türe, sağlayıcıya ve modele göre (yeniden eskiye)
     * @param searchMonth Bu ayın arama sayacı
     * @param apiFootball API-Football kotası; henüz istek yapılmadıysa null
     * @param apiFootballRequests API-Football istek özeti
     * @param runs Zaman aralıklı çalışmalar (en yeni önce)
     */
    public record Report(LocalDate from, LocalDate to, Totals totals, List<Daily> daily, SearchMonth searchMonth, Quota apiFootball,
                         Requests apiFootballRequests, List<RunView> runs) {
    }

    /**
     * @param calls Çağrı
     * @param failures Başarısız
     * @param inputTokens Girdi token
     * @param outputTokens Çıktı token
     * @param estimatedCostUsd Tahmini maliyet
     * @param averageDurationMs Ortalama süre
     * @param searchQueries Arama sorgusu
     */
    public record Totals(int calls, int failures, long inputTokens, long outputTokens, BigDecimal estimatedCostUsd, int averageDurationMs,
                         int searchQueries) {
    }

    /**
     * @param date Gün
     * @param purpose Tür
     * @param provider Sağlayıcı
     * @param model Model
     * @param calls Çağrı
     * @param failures Başarısız
     * @param inputTokens Girdi token
     * @param outputTokens Çıktı token
     * @param searchQueries Arama sorgusu
     * @param estimatedCostUsd Tahmini maliyet
     */
    public record Daily(LocalDate date, String purpose, String provider, String model, int calls, int failures, long inputTokens, long outputTokens,
                        int searchQueries, BigDecimal estimatedCostUsd) {
    }

    /**
     * Bu ayın (seçilen dönemden bağımsız) Google araması sayacı.
     *
     * @param used Kullanılan
     * @param limit Absences__MonthlySearchLimit (0 = sınırsız)
     * @param freeQuota Absences__FreeSearchesPerMonth (ücretsiz kota)
     */
    public record SearchMonth(int used, int limit, int freeQuota) {
    }

    /**
     * @param limit Günlük istek hakkı
     * @param remaining Kalan
     * @param updatedAt Son okunduğu an
     */
    public record Quota(int limit, int remaining, OffsetDateTime updatedAt) {
    }

    /**
     * @param requests İstek
     * @param failures Başarısız
     * @param averageDurationMs Ortalama süre
     * @param endpoints Uç noktaya göre (çoktan aza)
     * @param daily Güne göre (yeniden eskiye)
     * @param recent Son istekler (en çok 50)
     */
    public record Requests(int requests, int failures, int averageDurationMs, List<Endpoint> endpoints, List<RequestDay> daily, List<Request> recent) {
    }

    /**
     * @param endpoint Uç nokta
     * @param requests İstek
     * @param failures Başarısız
     * @param averageDurationMs Ortalama süre
     */
    public record Endpoint(String endpoint, int requests, int failures, int averageDurationMs) {
    }

    /**
     * @param date Gün
     * @param requests İstek
     * @param failures Başarısız
     */
    public record RequestDay(LocalDate date, int requests, int failures) {
    }

    /**
     * @param at Zaman
     * @param endpoint Uç nokta
     * @param query Sorgu
     * @param statusCode HTTP kodu
     * @param success Başarılı mı
     * @param error Hata
     * @param durationMs Süre
     * @param remaining İstekten sonra kalan kota
     */
    public record Request(OffsetDateTime at, String endpoint, String query, int statusCode, boolean success, String error, int durationMs,
                          Integer remaining) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param redis Spring'in string Redis istemcisi (API-Football kotası, v1 ile ortak kayıt)
     * @param json JSON eşleyici
     * @param clock Saat
     * @param redisInstanceName V1'in Redis öneki
     * @param monthlySearchLimit V1'deki Absences:MonthlySearchLimit
     * @param freeSearchesPerMonth V1'deki Absences:FreeSearchesPerMonth
     */
    public AiUsageReport(JdbcClient jdbc, StringRedisTemplate redis, JsonMapper json, Clock clock,
                         @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                         @Value("${Absences__MonthlySearchLimit:5000}") int monthlySearchLimit,
                         @Value("${Absences__FreeSearchesPerMonth:5000}") int freeSearchesPerMonth) {
        this.jdbc = jdbc;
        this.redis = redis;
        this.json = json;
        this.clock = clock;
        this.quotaKey = redisInstanceName + "apifootball:quota";
        this.monthlySearchLimit = monthlySearchLimit;
        this.freeSearchesPerMonth = freeSearchesPerMonth;
    }

    /**
     * @param days Son kaç gün (bugün dahil); 1–90 arasına sıkıştırılır
     * @return Rapor
     */
    public Report build(int days) {
        int clamped = Math.max(1, Math.min(MAX_DAYS, days));
        LocalDate to = LocalDate.now(clock.withZone(MatchProvider.ISTANBUL));
        LocalDate from = to.minusDays(clamped - 1L);
        OffsetDateTime fromTime = from.atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime();

        List<Row> rows = jdbc.sql("""
                select created_at, fixture_id, purpose, provider, model, success, input_tokens, output_tokens, search_queries, duration_ms,
                       estimated_cost_usd
                from matchforecast.ai_usages where created_at >= :from
                """)
            .param("from", fromTime)
            .query((rs, row) -> new Row(rs.getObject("created_at", OffsetDateTime.class).atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDateTime(),
                rs.getInt("fixture_id"), rs.getString("purpose"), rs.getString("provider"), rs.getString("model"), rs.getBoolean("success"),
                (Integer) rs.getObject("input_tokens"), (Integer) rs.getObject("output_tokens"), rs.getInt("search_queries"), rs.getInt("duration_ms"),
                rs.getBigDecimal("estimated_cost_usd")))
            .list();

        // Aylık arama sayacı seçilen dönemden bağımsızdır (ör. 7 gün seçiliyken de ayın tamamı).
        OffsetDateTime monthStart = to.withDayOfMonth(1).atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime();
        Integer monthSearches = jdbc.sql("select coalesce(sum(search_queries), 0) from matchforecast.ai_usages where created_at >= :from")
            .param("from", monthStart)
            .query(Integer.class)
            .single();

        return new Report(from, to, totals(rows), daily(rows),
            new SearchMonth(monthSearches, Math.max(0, monthlySearchLimit), Math.max(0, freeSearchesPerMonth)),
            quota(), requests(fromTime), AiUsageRuns.build(rows, RUN_GAP, MAX_RUNS));
    }

    /**
     * @param rows Dönemin çağrıları
     * @return Toplamlar (ortalama süre tam sayıya kesilir, v1'deki (int)Average)
     */
    static Totals totals(List<Row> rows) {
        return new Totals(rows.size(), (int) rows.stream().filter(r -> !r.success()).count(), sumTokens(rows, true), sumTokens(rows, false),
            cost(rows), rows.isEmpty() ? 0 : (int) rows.stream().mapToInt(Row::durationMs).average().orElse(0),
            rows.stream().mapToInt(Row::searchQueries).sum());
    }

    /**
     * @param rows Dönemin çağrıları
     * @return Güne, türe, sağlayıcıya ve modele göre toplamlar; gün yeniden eskiye, sonra tür / sağlayıcı / model
     */
    static List<Daily> daily(List<Row> rows) {
        Map<List<Object>, List<Row>> groups = new LinkedHashMap<>();
        rows.forEach(row -> groups.computeIfAbsent(List.of(row.createdAt().toLocalDate(), row.purpose(), row.provider(), row.model()),
            key -> new ArrayList<>()).add(row));

        return groups.values().stream()
            .map(group -> {
                Row first = group.get(0);

                return new Daily(first.createdAt().toLocalDate(), first.purpose(), first.provider(), first.model(), group.size(),
                    (int) group.stream().filter(r -> !r.success()).count(), sumTokens(group, true), sumTokens(group, false),
                    group.stream().mapToInt(Row::searchQueries).sum(), cost(group));
            })
            .sorted(Comparator.comparing(Daily::date).reversed().thenComparing(Daily::purpose).thenComparing(Daily::provider)
                .thenComparing(Daily::model))
            .toList();
    }

    /**
     * @return API-Football kotası (v1 ve v2'nin ortak kaydı, PascalCase); yoksa ya da okunamazsa null
     */
    private Quota quota() {
        try {
            String text = redis.opsForValue().get(quotaKey);
            if (text == null) {
                return null;
            }

            Map<?, ?> map = json.readValue(text, Map.class);

            return new Quota(((Number) map.get("Limit")).intValue(), ((Number) map.get("Remaining")).intValue(),
                OffsetDateTime.parse(Objects.toString(map.get("UpdatedAt"))));
        } catch (RuntimeException ex) {
            LOG.warn("API-Football quota could not be read: " + ex.getMessage());

            return null;
        }
    }

    /**
     * API-Football istek özeti (kayıtlar 30 gün tutulur). Uç nokta grupları veritabanında, günlük sayılar bellekte (İstanbul günü).
     *
     * @param fromTime Dönemin başı
     * @return Özet
     */
    private Requests requests(OffsetDateTime fromTime) {
        List<Endpoint> endpoints = jdbc.sql("""
                select endpoint, count(*) as requests, count(*) filter (where not success) as failures, avg(duration_ms) as duration
                from matchforecast.api_football_requests where created_at >= :from group by endpoint
                """)
            .param("from", fromTime)
            .query((rs, row) -> new Endpoint(rs.getString("endpoint"), rs.getInt("requests"), rs.getInt("failures"),
                (int) Math.rint(rs.getDouble("duration"))))
            .list()
            .stream()
            .sorted(Comparator.comparingInt(Endpoint::requests).reversed().thenComparing(Endpoint::endpoint))
            .toList();

        Map<LocalDate, int[]> days = new LinkedHashMap<>();
        jdbc.sql("select created_at, success from matchforecast.api_football_requests where created_at >= :from")
            .param("from", fromTime)
            .query((rs, row) -> Map.entry(rs.getObject(1, OffsetDateTime.class).atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate(), rs.getBoolean(2)))
            .list()
            .forEach(row -> {
                int[] counts = days.computeIfAbsent(row.getKey(), day -> new int[2]);
                counts[0]++;
                if (!row.getValue()) {
                    counts[1]++;
                }
            });
        List<RequestDay> daily = days.entrySet().stream()
            .map(e -> new RequestDay(e.getKey(), e.getValue()[0], e.getValue()[1]))
            .sorted(Comparator.comparing(RequestDay::date).reversed())
            .toList();

        List<Request> recent = jdbc.sql("""
                select created_at, endpoint, query, status_code, success, error, duration_ms, remaining
                from matchforecast.api_football_requests where created_at >= :from order by id desc limit
                """ + RECENT_REQUESTS)
            .param("from", fromTime)
            .query((rs, row) -> new Request(rs.getObject("created_at", OffsetDateTime.class).atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime(),
                rs.getString("endpoint"), rs.getString("query"), rs.getInt("status_code"), rs.getBoolean("success"), rs.getString("error"),
                rs.getInt("duration_ms"), (Integer) rs.getObject("remaining")))
            .list();

        int requests = endpoints.stream().mapToInt(Endpoint::requests).sum();
        int average = requests == 0 ? 0
            : (int) Math.rint(endpoints.stream().mapToDouble(e -> (double) e.averageDurationMs() * e.requests()).sum() / requests);

        return new Requests(requests, endpoints.stream().mapToInt(Endpoint::failures).sum(), average, endpoints, daily, recent);
    }

    private static long sumTokens(List<Row> rows, boolean input) {
        return rows.stream().mapToLong(r -> {
            Integer tokens = input ? r.inputTokens() : r.outputTokens();

            return tokens == null ? 0 : tokens;
        }).sum();
    }

    private static BigDecimal cost(List<Row> rows) {
        return rows.stream().map(Row::estimatedCostUsd).filter(Objects::nonNull).reduce(BigDecimal.ZERO, BigDecimal::add);
    }
}