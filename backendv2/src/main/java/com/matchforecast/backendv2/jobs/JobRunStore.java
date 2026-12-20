package com.matchforecast.backendv2.jobs;

import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;

import com.matchforecast.backendv2.matches.MatchProvider;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.dao.DataAccessException;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * İş çalışmalarının kalıcı kaydı (job_run_details) ve popüler takımlar (popular_teams); v1'deki JobRunStore ile aynı tablo ve satır.
 * V2'nin çalışması da v1'in admin panelinde görünür; maç listesindeki "Günün popüler maçları" günün son çalışmasının fixture_ids'inden okunur.
 * Fail-open: kayıt yazılamaz ya da okunamazsa iş başarısız sayılmaz, log'a düşer.
 */
@Component
public class JobRunStore {

    public static final String DAILY_FORECASTS = "daily-forecasts";

    private static final Log LOG = LogFactory.getLog(JobRunStore.class);

    private static final String INSERT = """
        INSERT INTO matchforecast.job_run_details
            (job, started_at, finished_at, force, triggered_by, total, generated, already_cached, failed, fixture_ids)
        VALUES (:job, :startedAt, :finishedAt, :force, :triggeredBy, :total, :generated, :alreadyCached,
                string_to_array(:failed, E'\\x1f'), string_to_array(:fixtureIds, ',')::integer[])
        """;

    private static final String LATEST_PICKED = """
        SELECT array_to_string(fixture_ids, ',') FROM matchforecast.job_run_details
        WHERE job = :job AND started_at >= :from AND started_at < :to
        ORDER BY started_at DESC
        LIMIT 1
        """;

    private final JdbcClient jdbc;

    /**
     * Çalışma özeti; v1'deki DailyForecastRunResponse.
     *
     * @param startedAt Başlangıç
     * @param finishedAt Bitiş
     * @param force Elle yeniden üretim mi
     * @param triggeredBy Elle başlatan; zamanlanmış çalışmada null
     * @param total Hedef maç sayısı
     * @param generated Üretilen
     * @param alreadyCached Zaten hazır olan
     * @param failed Başarısız maçlar ("Ev – Deplasman")
     * @param fixtureIds Hazırlanan maçlar
     */
    public record Run(OffsetDateTime startedAt, OffsetDateTime finishedAt, boolean force, String triggeredBy, int total, int generated,
                      int alreadyCached, List<String> failed, List<Integer> fixtureIds) {
    }

    /**
     * @param jdbc JDBC istemcisi
     */
    public JobRunStore(JdbcClient jdbc) {
        this.jdbc = jdbc;
    }

    /**
     * Çalışma satırını yazar.
     *
     * @param job İş adı (daily-forecasts)
     * @param run Özet
     */
    public void add(String job, Run run) {
        try {
            // Diziler metin olarak gönderilir (JDBC dizi bağlama sürücüye göre değişir); maç adlarında virgül olabileceği için ayraç birim ayırıcı (0x1F).
            jdbc.sql(INSERT)
                .param("job", job)
                .param("startedAt", run.startedAt())
                .param("finishedAt", run.finishedAt())
                .param("force", run.force())
                .param("triggeredBy", truncate(run.triggeredBy()))
                .param("total", run.total())
                .param("generated", run.generated())
                .param("alreadyCached", run.alreadyCached())
                .param("failed", String.join("\u001f", run.failed()))
                .param("fixtureIds", String.join(",", run.fixtureIds().stream().map(String::valueOf).toList()))
                .update();
        } catch (DataAccessException ex) {
            LOG.warn("Run of job " + job + " started at " + run.startedAt() + " could not be saved.", ex);
        }
    }

    /**
     * Günün son gece analizi çalışmasının hazırladığı maçlar (23:00'ten sonraki çalışma ertesi güne sayılır).
     *
     * @param day Gün (İstanbul)
     * @return Maç numaraları; çalışma yoksa ya da okunamazsa boş
     */
    public List<Integer> latestPicked(LocalDate day) {
        OffsetDateTime from = day.atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime().minus(DailyForecastTargets.MATCH_DAY_LEAD);
        try {
            String ids = jdbc.sql(LATEST_PICKED)
                .param("job", DAILY_FORECASTS)
                .param("from", from)
                .param("to", from.plusDays(1))
                .query(String.class)
                .optional()
                .orElse("");
            List<Integer> result = new ArrayList<>();
            for (String id : ids.split(",")) {
                if (!id.isBlank()) {
                    result.add(Integer.parseInt(id.strip()));
                }
            }

            return result;
        } catch (DataAccessException ex) {
            LOG.warn("Picked matches for " + day + " could not be read.", ex);

            return List.of();
        }
    }

    /**
     * Popüler takımlar (Yönetim › Zamanlanmış işler); her çalışmada okunur.
     *
     * @return Takım numaraları; okunamazsa boş
     */
    public Set<Integer> popularTeams() {
        try {
            return Set.copyOf(jdbc.sql("SELECT team_id FROM matchforecast.popular_teams").query(Integer.class).list());
        } catch (DataAccessException ex) {
            LOG.warn("Popular teams could not be read.", ex);

            return Set.of();
        }
    }

    private static String truncate(String value) {
        return value == null || value.length() <= 50 ? value : value.substring(0, 50);
    }
}