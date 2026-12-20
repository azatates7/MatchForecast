package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.util.List;

import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.stereotype.Component;

/**
 * Kullanıcı başına günlük maç analizi sınırı (Forecast__DailyMatchLimit, varsayılan 5); v1'deki ForecastDailyLimit ile aynı kural ve aynı Redis anahtarı, yani v1 ve v2'de açılan maçlar birlikte sayılır.
 * - Sayılan şey farklı maçlardır: aynı gün açılmış maç tekrar açılabilir, hak düşmez. Hangi açılışın sayılacağına ForecastService karar verir.
 * - Hak yalnızca analiz başarıyla dönünce düşer (record); AI hatası kullanıcının hakkını yemez.
 * - Gün İstanbul saatine göredir; anahtar tarihi içerdiği için gece yarısı kendiliğinden sıfırlanır (eski anahtar 2 günde silinir).
 * - Muaf: Admin, forecast.unlimited yetkisi ve misafir.
 * - Redis'e ulaşılamazsa sayaç forecast_requests'ten (bugün üretilen ya da görüntülenen farklı maçlar) okunur; veritabanına da ulaşılamazsa yeni maç açılmaz (AI maliyeti korunur).
 */
@Component
public class DailyMatchLimit {

    public static final String UNLIMITED_PERMISSION = "forecast.unlimited";

    private static final Log LOG = LogFactory.getLog(DailyMatchLimit.class);
    private static final Duration KEY_TTL = Duration.ofDays(2);

    private static final String OPENED_TODAY = """
        SELECT DISTINCT fixture_id FROM matchforecast.forecast_requests
        WHERE initiated_by = :user AND requested_at >= :since AND kind IN ('Generated', 'View')
        """;

    private final StringRedisTemplate redis;
    private final JdbcClient jdbc;
    private final Clock clock;
    private final String keyPrefix;
    private final int limit;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param jdbc JDBC istemcisi
     * @param clock Saat
     * @param redisInstanceName V1'in Redis öneki
     * @param limit Günlük farklı maç sınırı; 0 = sınırsız
     */
    public DailyMatchLimit(StringRedisTemplate redis, JdbcClient jdbc, Clock clock,
                           @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                           @Value("${matchforecast.forecast.daily-match-limit:5}") int limit) {
        this.redis = redis;
        this.jdbc = jdbc;
        this.clock = clock;
        this.keyPrefix = redisInstanceName + "forecast:daily:";
        this.limit = limit;
    }

    /**
     * @return Günlük farklı maç sınırı
     */
    public int limit() {
        return limit;
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Sınırdan muafsa true
     */
    public boolean isExempt(Jwt jwt) {
        return limit <= 0 || MatchAccess.isGuest(jwt) || V1JwtClaims.hasPermission(jwt, UNLIMITED_PERMISSION) || jwt.getSubject() == null;
    }

    /**
     * Maç açılabilir mi: muafsa, bugün zaten açılmışsa ya da hak varsa true.
     *
     * @param jwt Doğrulanmış token
     * @param fixtureId Maç numarası
     * @return Açılabilirse true
     */
    public boolean canOpen(Jwt jwt, int fixtureId) {
        if (isExempt(jwt)) {
            return true;
        }

        String key = key(jwt.getSubject(), today());
        try {
            Boolean contains = redis.opsForSet().isMember(key, String.valueOf(fixtureId));
            Long count = redis.opsForSet().size(key);
            if (contains != null && count != null) {
                return contains || count < limit;
            }
        } catch (DataAccessException ex) {
            LOG.warn("Daily limit could not be read from Redis; falling back to forecast_requests: " + ex.getMessage());
        }

        String userName = jwt.getClaimAsString(V1JwtClaims.NAME);
        if (userName == null || userName.isEmpty()) {
            return false;
        }

        try {
            List<Integer> opened = jdbc.sql(OPENED_TODAY)
                .param("user", userName)
                .param("since", today().atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime())
                .query(Integer.class)
                .list();

            return opened.contains(fixtureId) || opened.size() < limit;
        } catch (DataAccessException ex) {
            LOG.error("Daily limit could not be checked (Redis and database unavailable); fixture " + fixtureId + " blocked for " + userName, ex);

            return false;
        }
    }

    /**
     * Başarılı analizden sonra maç bugünün listesine eklenir (zaten varsa değişiklik olmaz). Redis'e yazılamazsa işlem kaydından sayılmaya devam eder.
     *
     * @param jwt Doğrulanmış token
     * @param fixtureId Maç numarası
     */
    public void record(Jwt jwt, int fixtureId) {
        if (isExempt(jwt)) {
            return;
        }

        String key = key(jwt.getSubject(), today());
        try {
            redis.opsForSet().add(key, String.valueOf(fixtureId));
            redis.expire(key, KEY_TTL);
        } catch (DataAccessException ex) {
            LOG.warn("Daily limit could not be recorded for fixture " + fixtureId + ": " + ex.getMessage());
        }
    }

    /**
     * V1 ile aynı anahtar: "{önek}forecast:daily:{sub}:{yyyy-MM-dd}".
     *
     * @param userId Kullanıcı numarası (sub)
     * @param day Gün (İstanbul)
     * @return Anahtar
     */
    String key(String userId, LocalDate day) {
        return keyPrefix + userId + ":" + day;
    }

    private LocalDate today() {
        return LocalDate.now(clock.withZone(MatchProvider.ISTANBUL));
    }
}