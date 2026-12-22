package com.matchforecast.backendv2.admin;

import java.sql.ResultSet;
import java.sql.SQLException;
import java.time.Clock;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Map;
import java.util.Optional;

import com.matchforecast.backendv2.forecasts.Broadcasters;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.matches.MatchOverrideStore;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * Maç bilgilerini elle düzeltme (admin paneli => Maç bilgileri; match_overrides, v1 ile ortak tablo); v1'deki MatchInfoController'ın iş kuralları.
 * Şimdilik yalnızca yayıncı kanalı. Ad tek biçimde saklanır ("tabii spor 1" => "Tabii Spor 1").
 * Kayıt hemen geçerlidir: ana sayfa kartları bir sonraki istekte yeni değeri gösterir (MatchOverrideStore önbelleği silinir; tahmin önbelleğine dokunulmaz, AI çağrılmaz).
 */
@Service
public class MatchInfoAdmin {

    private static final Log LOG = LogFactory.getLog(MatchInfoAdmin.class);
    private static final int LIST_LIMIT = 100;
    private static final String SELECT = "select fixture_id, match_label, league, kickoff, broadcast, updated_at, updated_by from matchforecast.match_overrides";

    private final JdbcClient jdbc;
    private final MatchProvider matches;
    private final ForecastService forecasts;
    private final MatchOverrideStore overrides;
    private final Clock clock;

    /**
     * Maçın bilgisi; v1'deki MatchInfoResponse. Zamanlar İstanbul saatiyle.
     *
     * @param fixtureId Maç numarası
     * @param matchLabel "Ev – Deplasman"
     * @param league Lig
     * @param kickoff Başlama zamanı
     * @param broadcast Elle girilen yayıncı; yoksa null
     * @param detectedBroadcast Araştırmanın bulduğu yayıncı (karşılaştırma için; listede null)
     * @param updatedAt Son değişiklik
     * @param updatedBy Son değiştiren
     */
    public record MatchInfoView(int fixtureId, String matchLabel, String league, OffsetDateTime kickoff, String broadcast, String detectedBroadcast,
                                OffsetDateTime updatedAt, String updatedBy) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param matches Maç sağlayıcı
     * @param forecasts Kayıtlı tahmin (araştırmanın bulduğu yayıncı)
     * @param overrides Elle girilen yayıncılar (önbellek)
     * @param clock Saat
     */
    public MatchInfoAdmin(JdbcClient jdbc, MatchProvider matches, ForecastService forecasts, MatchOverrideStore overrides, Clock clock) {
        this.jdbc = jdbc;
        this.matches = matches;
        this.forecasts = forecasts;
        this.overrides = overrides;
        this.clock = clock;
    }

    /**
     * @return Düzeltme girilmiş maçlar (en yeni maç önce, en fazla 100)
     */
    public List<MatchInfoView> list() {
        return jdbc.sql(SELECT + " order by kickoff desc, updated_at desc limit " + LIST_LIMIT)
            .query((rs, row) -> row(rs, null))
            .list();
    }

    /**
     * @param fixtureId Maç numarası
     * @return Maçın bilgisi, varsa düzeltmesi ve araştırmanın bulduğu yayıncı; maç yoksa boş
     */
    public Optional<MatchInfoView> get(int fixtureId) {
        Optional<MatchSummary> match = matches.getMatch(fixtureId);
        if (match.isEmpty()) {
            return Optional.empty();
        }

        String detected = normalize(forecasts.stored(fixtureId)
            .map(forecast -> forecast.get("absences") instanceof Map<?, ?> absences && absences.get("broadcast") instanceof String b ? b : null)
            .orElse(null));
        Optional<MatchInfoView> saved = jdbc.sql(SELECT + " where fixture_id = :id").param("id", fixtureId).query((rs, row) -> row(rs, detected)).optional();

        return Optional.of(saved.orElseGet(() -> new MatchInfoView(fixtureId, label(match.get()), match.get().league(),
            match.get().kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime(), null, detected, null, null)));
    }

    /**
     * Düzeltmeyi kaydeder; tüm alanlar boşsa satırı siler.
     *
     * @param fixtureId Maç numarası
     * @param broadcast Yayıncı; boşsa düzeltme kaldırılır
     * @param updatedBy Değiştiren kullanıcı adı
     * @return Maçın güncel bilgisi; maç yoksa boş
     */
    public Optional<MatchInfoView> save(int fixtureId, String broadcast, String updatedBy) {
        Optional<MatchSummary> match = matches.getMatch(fixtureId);
        if (match.isEmpty()) {
            return Optional.empty();
        }

        String name = normalize(broadcast);
        if (name == null) {
            // Tüm düzeltme alanları boş: satır tutulmaz.
            if (jdbc.sql("delete from matchforecast.match_overrides where fixture_id = :id").param("id", fixtureId).update() > 0) {
                overrides.invalidate();
                LOG.info("Match info override " + fixtureId + " cleared by " + updatedBy);
            }

            return get(fixtureId);
        }

        jdbc.sql("""
                insert into matchforecast.match_overrides (fixture_id, match_label, league, kickoff, broadcast, updated_at, updated_by)
                values (:id, :label, :league, :kickoff, :broadcast, :now, :updatedBy)
                on conflict (fixture_id) do update set match_label = excluded.match_label, league = excluded.league, kickoff = excluded.kickoff,
                    broadcast = excluded.broadcast, updated_at = excluded.updated_at, updated_by = excluded.updated_by
                """)
            .param("id", fixtureId)
            .param("label", label(match.get()))
            .param("league", match.get().league())
            .param("kickoff", match.get().kickoff())
            .param("broadcast", name)
            .param("now", OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL)))
            .param("updatedBy", updatedBy)
            .update();
        overrides.invalidate();
        LOG.info("Match info override " + fixtureId + " set (broadcast " + name + ") by " + updatedBy);

        return get(fixtureId);
    }

    /**
     * Düzeltmeyi kaldırır; araştırmanın bulduğu değer geri gelir.
     *
     * @param fixtureId Maç numarası
     * @param updatedBy Kaldıran kullanıcı adı
     * @return Sonuç (kayıt yoksa 404)
     */
    public AdminResult remove(int fixtureId, String updatedBy) {
        if (jdbc.sql("delete from matchforecast.match_overrides where fixture_id = :id").param("id", fixtureId).update() == 0) {
            return AdminResult.notFound();
        }

        overrides.invalidate();
        LOG.info("Match info override " + fixtureId + " removed by " + updatedBy);

        return AdminResult.ok();
    }

    /**
     * @param broadcast Kanal adı
     * @return Tek biçimde ad; boşsa null
     */
    static String normalize(String broadcast) {
        return broadcast == null || broadcast.isBlank() ? null : Broadcasters.name(broadcast.strip());
    }

    private static String label(MatchSummary match) {
        return match.homeTeam() + " – " + match.awayTeam();
    }

    private static MatchInfoView row(ResultSet rs, String detected) throws SQLException {
        return new MatchInfoView(rs.getInt("fixture_id"), rs.getString("match_label"), rs.getString("league"), istanbul(rs, "kickoff"),
            rs.getString("broadcast"), detected, istanbul(rs, "updated_at"), rs.getString("updated_by"));
    }

    private static OffsetDateTime istanbul(ResultSet rs, String column) throws SQLException {
        OffsetDateTime value = rs.getObject(column, OffsetDateTime.class);

        return value == null ? null : value.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime();
    }
}