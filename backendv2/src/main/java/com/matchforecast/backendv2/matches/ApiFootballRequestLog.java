package com.matchforecast.backendv2.matches;

import java.nio.charset.StandardCharsets;
import java.sql.Timestamp;
import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;

import jakarta.annotation.PreDestroy;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.dao.DataAccessException;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Component;

/**
 * API-Football istek kaydı (api_football_requests); v1'deki ApiFootballRequestLog + ApiFootballRequestLogWriter ile aynı tablo ve kurallar. Yönetim panelinin "AI kullanımı" sekmesi iki API'nin isteklerini birlikte gösterir.
 * - record isteği bekletmez: sınırlı kuyruğa atılır (10.000; dolarsa en eskisi düşer), 5 saniyede bir toplu yazılır.
 * - Veritabanı hatası isteği hiçbir zaman bozmaz (yalnızca loglanır); 30 günden eski kayıtlar günde bir silinir (v1 de siler, iki taraf aynı kuralı uygular).
 * - Uygulama kapanırken kuyrukta kalanlar yazılır.
 */
@Component
public class ApiFootballRequestLog {

    public static final int RETENTION_DAYS = 30;

    private static final int MAX_TEXT = 300;
    private static final int QUEUE_SIZE = 10_000;
    private static final Duration FLUSH_INTERVAL = Duration.ofSeconds(5);
    private static final Log LOG = LogFactory.getLog(ApiFootballRequestLog.class);

    private static final String INSERT = """
        INSERT INTO matchforecast.api_football_requests (endpoint, query, status_code, success, error, duration_ms, remaining, created_at)
        VALUES (?, ?, ?, ?, ?, ?, ?, ?)
        """;

    /**
     * Bir istek.
     *
     * @param endpoint Yol, sorgusuz ("fixtures", "fixtures/lineups")
     * @param query Sorgu; uzunsa kısaltılır
     * @param statusCode HTTP durumu; bağlantı hatasında 0
     * @param success HTTP 2xx ve "errors" alanı boş
     * @param error API-Football hatası ya da HTTP / bağlantı hatası
     * @param durationMs Süre (ms)
     * @param remaining Günlük kalan istek; başlık yoksa null
     * @param createdAt Zaman
     */
    public record Entry(String endpoint, String query, int statusCode, boolean success, String error, int durationMs, Integer remaining,
                        Instant createdAt) {
    }

    private final BlockingQueue<Entry> queue = new ArrayBlockingQueue<>(QUEUE_SIZE);
    private final JdbcTemplate jdbc;
    private final Clock clock;
    private final ScheduledExecutorService writer = Executors.newSingleThreadScheduledExecutor(runnable -> {
        Thread thread = new Thread(runnable, "api-football-request-log");
        thread.setDaemon(true);

        return thread;
    });
    private Instant lastCleanup = Instant.EPOCH;

    /**
     * @param jdbc JDBC şablonu (toplu yazma)
     * @param clock Saat
     */
    public ApiFootballRequestLog(JdbcTemplate jdbc, Clock clock) {
        this.jdbc = jdbc;
        this.clock = clock;
        writer.scheduleWithFixedDelay(this::flushSafely, FLUSH_INTERVAL.toMillis(), FLUSH_INTERVAL.toMillis(), TimeUnit.MILLISECONDS);
    }

    /**
     * İsteği kuyruğa ekler; kuyruk doluysa en eski kayıt düşer.
     *
     * @param path İstek yolu ("/fixtures")
     * @param query Sorgu ("date=2026-12-07&timezone=..."); yoksa null
     * @param statusCode HTTP durumu; bağlantı hatasında 0
     * @param error Hata metni; yoksa null
     * @param durationMs Süre (ms)
     * @param remaining Günlük kalan istek; yoksa null
     */
    public void record(String path, String query, int statusCode, String error, int durationMs, Integer remaining) {
        String endpoint = trim(path == null ? "" : stripSlashes(path), 50);
        Entry entry = new Entry(endpoint == null ? "" : endpoint, trim(query, MAX_TEXT), statusCode, statusCode >= 200 && statusCode < 300 && error == null,
            trim(error, MAX_TEXT), durationMs, remaining, clock.instant());
        while (!queue.offer(entry)) {
            queue.poll();
        }
    }

    /**
     * Cevabın üst düzey "errors" alanı boş değilse metni (API-Football hataları 200 ile döner); v1'deki ErrorsOf.
     * Gövde tamamen ayrıştırılmaz: "errors": anahtarı aranır, değeri [] / {} değilse ilk 300 karakter alınır.
     *
     * @param body Cevap gövdesi
     * @return Hata metni; yoksa null
     */
    public static String errorsOf(byte[] body) {
        String text = new String(body, StandardCharsets.UTF_8);
        int at = text.indexOf("\"errors\":");
        if (at < 0) {
            return null;
        }

        String rest = text.substring(at + 9).stripLeading();
        if (rest.isEmpty() || rest.startsWith("[]") || rest.startsWith("{}")) {
            return null;
        }

        int end = -1;
        for (int i = 0; i < rest.length(); i++) {
            if (rest.charAt(i) == ']' || rest.charAt(i) == '}') {
                end = i;
                break;
            }
        }

        String value = end < 0 ? rest : rest.substring(0, end + 1);

        return value.length() <= MAX_TEXT ? value : value.substring(0, MAX_TEXT);
    }

    /**
     * Kuyruktakileri yazar; günde bir eski kayıtları siler.
     */
    void flush() {
        List<Entry> batch = new ArrayList<>();
        queue.drainTo(batch);
        if (batch.isEmpty()) {
            return;
        }

        jdbc.batchUpdate(INSERT, batch, batch.size(), (statement, entry) -> {
            statement.setString(1, entry.endpoint());
            statement.setString(2, entry.query());
            statement.setInt(3, entry.statusCode());
            statement.setBoolean(4, entry.success());
            statement.setString(5, entry.error());
            statement.setInt(6, entry.durationMs());
            statement.setObject(7, entry.remaining());
            statement.setTimestamp(8, Timestamp.from(entry.createdAt()));
        });

        Instant now = clock.instant();
        if (Duration.between(lastCleanup, now).compareTo(Duration.ofDays(1)) > 0) {
            lastCleanup = now;
            int deleted = jdbc.update("DELETE FROM matchforecast.api_football_requests WHERE created_at < ?",
                Timestamp.from(now.minus(Duration.ofDays(RETENTION_DAYS))));
            if (deleted > 0) {
                LOG.info(deleted + " API-Football request logs older than " + RETENTION_DAYS + " days deleted.");
            }
        }
    }

    private void flushSafely() {
        try {
            flush();
        } catch (DataAccessException | IllegalStateException ex) {
            LOG.warn("API-Football request logs could not be written: " + ex.getMessage());
        }
    }

    /**
     * Uygulama kapanırken kuyrukta kalanlar yazılır.
     */
    @PreDestroy
    void shutdown() {
        writer.shutdown();
        flushSafely();
    }

    private static String stripSlashes(String path) {
        int start = 0;
        int end = path.length();
        while (start < end && path.charAt(start) == '/') {
            start++;
        }

        while (end > start && path.charAt(end - 1) == '/') {
            end--;
        }

        return path.substring(start, end);
    }

    private static String trim(String text, int max) {
        if (text == null || text.isEmpty()) {
            return null;
        }

        return text.length() <= max ? text : text.substring(0, max);
    }
}