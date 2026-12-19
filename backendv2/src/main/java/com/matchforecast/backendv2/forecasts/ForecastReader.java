package com.matchforecast.backendv2.forecasts;

import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Optional;

import com.matchforecast.backendv2.forecasts.ForecastSettlement.Result;
import com.matchforecast.backendv2.forecasts.ForecastSettlement.StoredForecast;
import com.matchforecast.backendv2.matches.MatchSummary;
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
 * - "Hazır mı" bilgisi v1'in tahmin önbelleğinden (forecast:v6:<maç>) okunur: tahminleri şimdilik yalnızca v1 üretiyor, doğru kaynak orası. Yalnızca anahtar varlığına bakılır, içerik okunmaz.
 * - Kayıtlı tahmin forecasts.result_json'dan okunur (camelCase, API yanıtıyla aynı biçim).
 */
@Service
public class ForecastReader {

    private static final Log LOG = LogFactory.getLog(ForecastReader.class);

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
        if (matches.isEmpty()) {
            return List.of();
        }

        try {
            List<Object> exists = redis.executePipelined((RedisCallback<Object>) connection -> {
                existsAll(connection, matches);

                return null;
            });

            List<Integer> ids = new ArrayList<>();
            for (int i = 0; i < matches.size() && i < exists.size(); i++) {
                if (Boolean.TRUE.equals(exists.get(i))) {
                    ids.add(matches.get(i).id());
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
            .filter(text -> !text.isBlank());
    }

    /**
     * Her maç için EXISTS komutunu pipeline'a ekler.
     *
     * @param connection Redis bağlantısı
     * @param matches Maçlar
     */
    private void existsAll(RedisConnection connection, List<MatchSummary> matches) {
        for (MatchSummary match : matches) {
            connection.keyCommands().exists((v1ForecastKeyPrefix + match.id()).getBytes(StandardCharsets.UTF_8));
        }
    }
}