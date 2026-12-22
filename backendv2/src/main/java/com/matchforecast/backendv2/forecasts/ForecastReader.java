package com.matchforecast.backendv2.forecasts;

import java.nio.charset.StandardCharsets;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.function.Function;

import com.matchforecast.backendv2.forecasts.ForecastSettlement.Result;
import com.matchforecast.backendv2.forecasts.ForecastSettlement.StoredForecast;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.TeamNames;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.connection.RedisConnection;
import org.springframework.data.redis.core.RedisCallback;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * Hazır tahminleri okur; AI çağırmaz, günlük analiz hakkından düşmez.
 * - "Hazır mı" bilgisi v1'in tahmin önbelleğinden (forecast:v6:<maç>) okunur. Yalnızca anahtar varlığına bakılır, içerik okunmaz.
 * - Kayıtlı tahmin forecasts.result_json'dan okunur (camelCase, API yanıtıyla aynı biçim).
 */
@Service
public class ForecastReader {

    private static final Log LOG = LogFactory.getLog(ForecastReader.class);
    private static final String POSTPONED = "PST";

    private final StringRedisTemplate redis;
    private final JdbcClient jdbc;
    private final JsonMapper json;
    private final String v1ForecastKeyPrefix;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param jdbc JDBC istemcisi
     * @param json JSON eşleyici
     * @param redisInstanceName V1'in Redis öneki
     */
    public ForecastReader(StringRedisTemplate redis, JdbcClient jdbc, JsonMapper json,
                          @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName) {
        this.redis = redis;
        this.jdbc = jdbc;
        this.json = json;
        this.v1ForecastKeyPrefix = redisInstanceName + "forecast:v6:";
    }

    /**
     * Tahmini önbellekte hazır olan (anında açılan) maçların numaraları; liste bunları işaretler.
     * Tüm anahtarlar tek seferde (pipeline) sorulur. Redis'e ulaşılamazsa boş liste (v1'deki gibi fail-open).
     *
     * @param matches Maçlar
     * @return Hazır olanların numaraları
     */
    public List<Integer> analyzedIds(List<MatchSummary> matches) {
        return cachedIds(matches.stream().map(MatchSummary::id).toList());
    }

    /**
     * Tahmini v1'in önbelleğinde olan maçlar; analyzedIds ile aynı kontrol, maç bilgisi olmadan.
     *
     * @param fixtureIds Maç numaraları
     * @return Önbellekte olanların numaraları
     */
    public List<Integer> cachedIds(List<Integer> fixtureIds) {
        if (fixtureIds.isEmpty()) {
            return List.of();
        }

        try {
            List<Object> exists = redis.executePipelined((RedisCallback<Object>) connection -> {
                existsAll(connection, fixtureIds);

                return null;
            });

            List<Integer> ids = new ArrayList<>();
            for (int i = 0; i < fixtureIds.size() && i < exists.size(); i++) {
                if (Boolean.TRUE.equals(exists.get(i))) {
                    ids.add(fixtureIds.get(i));
                }
            }

            return ids;
        } catch (DataAccessException ex) {
            LOG.warn("Analyzed forecast check failed: " + ex.getMessage());

            return List.of();
        }
    }

    /**
     * Kayıtlı tahmin JSON'u (Map olarak; görüntüleyene göre alan çıkarmak ve kadro değeri eklemek için).
     *
     * @param fixtureId Maç numarası
     * @return Tahmin; kayıt yoksa ya da okunamıyorsa boş
     */
    @SuppressWarnings("unchecked")
    public Optional<Map<String, Object>> saved(int fixtureId) {
        return resultJson(fixtureId).flatMap(text -> {
            try {
                return Optional.of((Map<String, Object>) json.readValue(text, Map.class));
            } catch (JacksonException ex) {
                LOG.warn("Saved forecast of fixture " + fixtureId + " could not be read: " + ex.getMessage());

                return Optional.empty();
            }
        });
    }

    /**
     * Değerlendirme için kayıtlı tahmin.
     *
     * @param fixtureId Maç numarası
     * @return Tahmin; kayıt yoksa ya da okunamıyorsa boş
     */
    public Optional<StoredForecast> storedForecast(int fixtureId) {
        return resultJson(fixtureId).flatMap(text -> {
            try {
                return Optional.of(json.readValue(text, StoredForecast.class));
            } catch (JacksonException ex) {
                return Optional.empty();
            }
        });
    }

    /**
     * Geçmiş günün maç listesi: o gün (İstanbul) başlayan ve tahmini kayıtlı maçlar, başlama saatine göre; v1'deki AnalyzedOnDayAsync.
     * Maç bilgisi kayıttaki tahminin "match" alanından (üretim anındaki hali); skor ve durum match_results'tan. Sonucu henüz yazılmamış ya da ertelenmiş ("PST") maçta güncel hali current'tan istenir, alınamazsa kayıttaki hali kalır.
     *
     * @param day Gün
     * @param current Maçın güncel hali (fikstür önbelleği); yoksa boş
     * @return Maçlar
     */
    public List<MatchSummary> analyzedOnDay(LocalDate day, Function<Integer, Optional<MatchSummary>> current) {
        OffsetDateTime from = day.atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime();
        List<String> rows = jdbc.sql("""
                select result_json::text from matchforecast.forecasts
                where kickoff >= :from and kickoff < :to
                order by kickoff
                """)
            .param("from", from)
            .param("to", day.plusDays(1).atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime())
            .query(String.class)
            .list();

        List<MatchSummary> saved = new ArrayList<>();
        for (String row : rows) {
            MatchSummary match = savedMatch(row);
            if (match != null) {
                saved.add(match);
            }
        }

        Map<Integer, SettledResult> results = new HashMap<>();
        if (!saved.isEmpty()) {
            jdbc.sql("""
                    select fixture_id, status, home_goals, away_goals, half_time_home_goals, half_time_away_goals
                    from matchforecast.match_results where fixture_id in (:ids)
                    """)
                .param("ids", saved.stream().map(MatchSummary::id).toList())
                .query((rs, rowNum) -> new SettledResult(rs.getInt("fixture_id"), rs.getString("status"), (Integer) rs.getObject("home_goals"),
                    (Integer) rs.getObject("away_goals"), (Integer) rs.getObject("half_time_home_goals"), (Integer) rs.getObject("half_time_away_goals")))
                .list()
                .forEach(result -> results.put(result.fixtureId(), result));
        }

        List<MatchSummary> list = new ArrayList<>();
        for (MatchSummary match : saved) {
            SettledResult result = results.get(match.id());
            if (result != null && !POSTPONED.equalsIgnoreCase(result.status())) {
                list.add(withResult(match, result));
            } else {
                MatchSummary fresh;
                try {
                    fresh = current.apply(match.id()).orElse(match);
                } catch (RuntimeException ex) {
                    fresh = match;
                }

                list.add(fresh);
            }
        }

        return list;
    }

    /**
     * @param fixtureId Maç
     * @param status Durum (FT / AET / PEN / PST ...)
     * @param homeGoals Ev sahibi golü
     * @param awayGoals Deplasman golü
     * @param halfTimeHome İlk yarı ev sahibi
     * @param halfTimeAway İlk yarı deplasman
     */
    record SettledResult(int fixtureId, String status, Integer homeGoals, Integer awayGoals, Integer halfTimeHome, Integer halfTimeAway) {
    }

    static MatchSummary withResult(MatchSummary m, SettledResult r) {
        return new MatchSummary(m.id(), m.kickoff(), m.league(), m.country(), m.homeTeam(), m.awayTeam(), r.status(), null, null, m.referee(),
            r.homeGoals(), r.awayGoals(), m.homeTeamId(), m.awayTeamId(), r.halfTimeHome(), r.halfTimeAway(), m.venueName(), m.venueCity(),
            m.refereeCountry(), m.leagueId(), m.season(), m.round());
    }

    /**
     * Kayıtlı tahmindeki maç (üretim anındaki hali, İstanbul saatiyle); AI ve API-Football çağrılmaz (paylaşım önizlemesi).
     *
     * @param fixtureId Maç numarası
     * @return Maç; kayıt yoksa ya da okunamıyorsa boş
     */
    public Optional<MatchSummary> storedMatch(int fixtureId) {
        return resultJson(fixtureId).map(this::savedMatch);
    }

    /**
     * @param resultJson Kayıtlı tahmin
     * @return Tahminin "match" alanı; okunamazsa null
     */
    MatchSummary savedMatch(String resultJson) {
        try {
            Map<?, ?> root = json.readValue(TeamNames.fix(resultJson), Map.class);
            Object match = root.get("match");
            if (match == null) {
                return null;
            }

            MatchSummary summary = json.convertValue(match, MatchSummary.class);

            return summary.kickoff() == null ? null
                : withKickoff(summary, summary.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime());
        } catch (JacksonException | IllegalArgumentException ex) {
            return null;
        }
    }

    private static MatchSummary withKickoff(MatchSummary m, OffsetDateTime kickoff) {
        return new MatchSummary(m.id(), kickoff, m.league(), m.country(), m.homeTeam(), m.awayTeam(), m.status(), m.elapsed(), m.elapsedExtra(),
            m.referee(), m.homeGoals(), m.awayGoals(), m.homeTeamId(), m.awayTeamId(), m.halftimeHome(), m.halftimeAway(), m.venueName(), m.venueCity(),
            m.refereeCountry(), m.leagueId(), m.season(), m.round());
    }

    /**
     * Match_results'taki sonuç (maçtan ~2,5 saat sonra toplanır).
     *
     * @param fixtureId Maç numarası
     * @return Sonuç; henüz yoksa boş
     */
    public Optional<Result> matchResult(int fixtureId) {
        return jdbc.sql("""
                select home_goals, away_goals, half_time_home_goals, half_time_away_goals, home_yellow_cards, away_yellow_cards
                from matchforecast.match_results where fixture_id = :fixtureId
                """)
            .param("fixtureId", fixtureId)
            .query((rows, rowNum) -> new Result(
                (Integer) rows.getObject("home_goals"), (Integer) rows.getObject("away_goals"),
                (Integer) rows.getObject("half_time_home_goals"), (Integer) rows.getObject("half_time_away_goals"),
                (Integer) rows.getObject("home_yellow_cards"), (Integer) rows.getObject("away_yellow_cards")))
            .optional();
    }

    /**
     * @param fixtureId Maç numarası
     * @return Forecasts.result_json; yoksa boş
     */
    private Optional<String> resultJson(int fixtureId) {
        return jdbc.sql("select result_json::text from matchforecast.forecasts where fixture_id = :fixtureId")
            .param("fixtureId", fixtureId)
            .query(String.class)
            .optional()
            .filter(text -> !text.isBlank())
            .map(TeamNames::fix);
    }

    /**
     * Her maç için EXISTS komutunu pipeline'a ekler.
     *
     * @param connection Redis bağlantısı
     * @param fixtureIds Maç numaraları
     */
    private void existsAll(RedisConnection connection, List<Integer> fixtureIds) {
        for (Integer fixtureId : fixtureIds) {
            connection.keyCommands().exists((v1ForecastKeyPrefix + fixtureId).getBytes(StandardCharsets.UTF_8));
        }
    }
}