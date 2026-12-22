package com.matchforecast.backendv2.links;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.links.TransfermarktCsv.Row;
import com.matchforecast.backendv2.locks.DistributedLock;
import jakarta.annotation.PreDestroy;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.boot.ApplicationArguments;
import org.springframework.boot.ApplicationRunner;
import org.springframework.jdbc.core.JdbcTemplate;
import org.springframework.stereotype.Service;
import org.springframework.transaction.support.TransactionTemplate;

/**
 * Transfermarkt eşleştirmesini (transfermarkt_links) reep CSV'lerinden içe aktarır; v1'deki TransfermarktImportJob ile aynı kurallar.
 * - Hiç satır okunamazsa mevcut tablo silinmez. Okunursa tablo tek işlemde boşaltılıp yeniden doldurulur; hata olursa eski veri kalır.
 * - Panelden başlatılır. Tablo hiç doldurulmamışsa açılışta da başlar (Transfermarkt__ImportOnStartup).
 * - JobsV2__TransfermarktImport kapalıyken çalışmaz; v1'in içe aktarmasıyla aynı anda tabloyu değiştirmesinler.
 */
@Service
public class TransfermarktImport implements ApplicationRunner {

    private static final String RUNNING_KEY = "jobs:transfermarkt-import:running";
    private static final Duration RUNNING_TTL = Duration.ofHours(1);
    private static final int BATCH_SIZE = 2000;
    private static final Log LOG = LogFactory.getLog(TransfermarktImport.class);

    private final HttpClient http = HttpClient.newBuilder().connectTimeout(Duration.ofSeconds(15)).followRedirects(HttpClient.Redirect.NORMAL).build();
    private final ExecutorService background = Executors.newSingleThreadExecutor(runnable -> {
        Thread thread = new Thread(runnable, "transfermarkt-import");
        thread.setDaemon(true);

        return thread;
    });
    private final JdbcTemplate jdbc;
    private final TransactionTemplate transactions;
    private final DistributedLock locks;
    private final Clock clock;
    private final boolean enabled;
    private final boolean importOnStartup;
    private final String teamsUrl;
    private final String peopleUrl;

    /**
     * @param jdbc JDBC (toplu ekleme)
     * @param transactions İşlem yönetimi
     * @param locks Örnekler arası kilit
     * @param clock Saat
     * @param jobs İş ayarları
     * @param importOnStartup Tablo boşsa açılışta içe aktarılsın mı
     * @param teamsUrl Kulüp CSV adresi
     * @param peopleUrl Oyuncu CSV adresi
     */
    public TransfermarktImport(JdbcTemplate jdbc, TransactionTemplate transactions, DistributedLock locks, Clock clock, JobsProperties jobs,
                               @Value("${Transfermarkt__ImportOnStartup:true}") boolean importOnStartup,
                               @Value("${Transfermarkt__TeamsCsvUrl:https://raw.githubusercontent.com/withqwerty/reep/main/data/teams.csv}") String teamsUrl,
                               @Value("${Transfermarkt__PeopleCsvUrl:https://raw.githubusercontent.com/withqwerty/reep/main/data/people.csv}") String peopleUrl) {
        this.jdbc = jdbc;
        this.transactions = transactions;
        this.locks = locks;
        this.clock = clock;
        this.enabled = jobs.transfermarktImport();
        this.importOnStartup = importOnStartup;
        this.teamsUrl = teamsUrl;
        this.peopleUrl = peopleUrl;
    }

    /**
     * @return İçe aktarma v2'de açık mı (JobsV2__TransfermarktImport)
     */
    public boolean isEnabled() {
        return enabled;
    }

    /**
     * Tablo hiç doldurulmadıysa (kulüp ad anahtarı yok) içe aktarmayı başlatır.
     *
     * @param args Uygulama argümanları
     */
    @Override
    public void run(ApplicationArguments args) {
        if (!enabled || !importOnStartup) {
            return;
        }

        try {
            Boolean filled = jdbc.queryForObject(
                "SELECT EXISTS (SELECT 1 FROM matchforecast.transfermarkt_links WHERE kind = 'team' AND name_key <> '')", Boolean.class);
            if (Boolean.FALSE.equals(filled)) {
                startInBackground();
            }
        } catch (RuntimeException ex) {
            LOG.warn("Transfermarkt links could not be checked at startup.", ex);
        }
    }

    /**
     * İçe aktarmayı arka planda başlatır (birkaç dakika sürebilir).
     */
    public void startInBackground() {
        background.execute(() -> {
            try {
                importAll();
            } catch (RuntimeException ex) {
                LOG.error("Transfermarkt import failed; existing links are kept.", ex);
            }
        });
    }

    private void importAll() {
        DistributedLock.Lease lease = locks.acquire(RUNNING_KEY, RUNNING_TTL, false);
        if (!lease.acquired()) {
            LOG.info("Transfermarkt import skipped: another import is running.");

            return;
        }

        try {
            List<Row> teams = download(teamsUrl, TransfermarktLinks.TEAM);
            List<Row> players = download(peopleUrl, TransfermarktLinks.PLAYER);
            if (teams.isEmpty() && players.isEmpty()) {
                LOG.error("Transfermarkt import read no rows; existing links are kept. Check Transfermarkt:TeamsCsvUrl / PeopleCsvUrl.");

                return;
            }

            List<Row> rows = new ArrayList<>(teams);
            rows.addAll(players);
            replace(rows);
            LOG.info("Transfermarkt import: " + teams.size() + " team rows, " + players.size() + " players.");
        } finally {
            locks.release(RUNNING_KEY, lease);
        }
    }

    /**
     * @param rows Tablonun yeni içeriği
     */
    void replace(List<Row> rows) {
        OffsetDateTime now = OffsetDateTime.now(clock);
        transactions.executeWithoutResult(status -> {
            jdbc.update("DELETE FROM matchforecast.transfermarkt_links");
            jdbc.batchUpdate("""
                INSERT INTO matchforecast.transfermarkt_links (kind, api_football_id, transfermarkt_id, name, name_key, imported_at)
                VALUES (?, ?, ?, ?, ?, ?)
                """, rows, BATCH_SIZE, (statement, row) -> {
                    statement.setString(1, row.kind());
                    statement.setInt(2, row.apiFootballId());
                    statement.setInt(3, row.transfermarktId());
                    statement.setString(4, row.name());
                    statement.setString(5, row.nameKey());
                    statement.setObject(6, now);
                });
        });
    }

    private List<Row> download(String url, String kind) {
        HttpRequest request = HttpRequest.newBuilder(URI.create(url)).timeout(Duration.ofMinutes(2)).GET().build();
        try {
            HttpResponse<InputStream> response = http.send(request, HttpResponse.BodyHandlers.ofInputStream());
            try (InputStream body = response.body(); BufferedReader reader = new BufferedReader(new InputStreamReader(body, StandardCharsets.UTF_8))) {
                if (response.statusCode() != 200) {
                    throw new IOException("HTTP " + response.statusCode());
                }

                List<Row> rows = TransfermarktCsv.parse(reader, kind);
                if (rows.isEmpty()) {
                    LOG.warn("Transfermarkt import: no usable rows in " + url + ".");
                }

                return rows;
            }
        } catch (IOException ex) {
            LOG.warn("Transfermarkt import: " + url + " could not be read.", ex);
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();
        }

        return List.of();
    }

    @PreDestroy
    void shutdown() {
        background.shutdownNow();
    }
}
