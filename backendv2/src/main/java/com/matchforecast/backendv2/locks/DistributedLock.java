package com.matchforecast.backendv2.locks;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.UUID;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.data.redis.core.script.DefaultRedisScript;
import org.springframework.data.redis.core.script.RedisScript;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * Örnekler arası kilit; v1'deki DistributedLock ile aynı kurallar ve aynı anahtarlar (v1'in Redis öneki), yani iki API aynı kilidi görür.
 * - Önce Redis (SET NX PX, sahipli); Redis'e ulaşılamazsa veritabanı (distributed_locks).
 * - failOpen: ikisine de ulaşılamazsa true => kilitsiz devam, false => alınamadı (iş atlanır; aynı işin tekrar tekrar yapılmasındansa yapılmaması tercih edilir).
 * - Kilidi yalnızca sahibi bırakır; bırakılamayan kilit süresi dolunca düşer.
 */
@Component
public class DistributedLock {

    private static final Log LOG = LogFactory.getLog(DistributedLock.class);

    private static final RedisScript<Long> RELEASE = new DefaultRedisScript<>(
        "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end", Long.class);

    // Satır yoksa eklenir, süresi dolmuşsa devralınır; kilit başkasındaysa hiçbir satır değişmez.
    private static final String ACQUIRE_ROW = """
        INSERT INTO matchforecast.distributed_locks AS held (key, token, expires_at) VALUES (:key, :token, :expiresAt)
        ON CONFLICT (key) DO UPDATE SET token = EXCLUDED.token, expires_at = EXCLUDED.expires_at WHERE held.expires_at <= :now
        """;

    private enum Store {
        NONE,
        REDIS,
        DATABASE
    }

    /**
     * Kilit denemesinin sonucu.
     */
    public static final class Lease {

        private static final Lease BUSY = new Lease(false, null, Store.NONE);
        private static final Lease UNLOCKED = new Lease(true, null, Store.NONE);

        private final boolean acquired;
        private final String token;
        private final Store store;

        private Lease(boolean acquired, String token, Store store) {
            this.acquired = acquired;
            this.token = token;
            this.store = store;
        }

        /**
         * @return Kilit alındıysa (ya da kilitsiz devam edilecekse) true
         */
        public boolean acquired() {
            return acquired;
        }
    }

    private final StringRedisTemplate redis;
    private final JdbcClient jdbc;
    private final Clock clock;
    private final String keyPrefix;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param jdbc JDBC istemcisi (yedek kilit)
     * @param clock Saat
     * @param redisInstanceName V1'in Redis öneki
     */
    public DistributedLock(StringRedisTemplate redis, JdbcClient jdbc, Clock clock,
                           @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName) {
        this.redis = redis;
        this.jdbc = jdbc;
        this.clock = clock;
        this.keyPrefix = redisInstanceName;
    }

    /**
     * @param key Anahtar (öneksiz, ör. "jobs:pre-match:running")
     * @param ttl Kilidin süresi
     * @param failOpen Redis'e de veritabanına da ulaşılamazsa kilitsiz devam edilsin mi
     * @return Sonuç
     */
    public Lease acquire(String key, Duration ttl, boolean failOpen) {
        String token = UUID.randomUUID().toString().replace("-", "");
        try {
            Boolean taken = redis.opsForValue().setIfAbsent(keyPrefix + key, token, ttl);

            return Boolean.TRUE.equals(taken) ? new Lease(true, token, Store.REDIS) : Lease.BUSY;
        } catch (DataAccessException ex) {
            LOG.warn("Redis lock for " + key + " could not be taken; trying the database: " + ex.getMessage());
        }

        try {
            OffsetDateTime now = OffsetDateTime.now(clock);
            int rows = jdbc.sql(ACQUIRE_ROW)
                .param("key", key)
                .param("token", token)
                .param("expiresAt", now.plus(ttl))
                .param("now", now)
                .update();

            return rows > 0 ? new Lease(true, token, Store.DATABASE) : Lease.BUSY;
        } catch (DataAccessException ex) {
            LOG.warn("Database lock for " + key + " could not be taken (Redis is unavailable too).", ex);

            return failOpen ? Lease.UNLOCKED : Lease.BUSY;
        }
    }

    /**
     * Kilidi yalnızca hâlâ bu sahibindeyse bırakır; hata yutulur.
     *
     * @param key Anahtar (öneksiz)
     * @param lease acquire'ın sonucu
     */
    public void release(String key, Lease lease) {
        try {
            if (lease.store == Store.REDIS) {
                redis.execute(RELEASE, List.of(keyPrefix + key), lease.token);
            } else if (lease.store == Store.DATABASE) {
                jdbc.sql("DELETE FROM matchforecast.distributed_locks WHERE key = :key AND token = :token")
                    .param("key", key)
                    .param("token", lease.token)
                    .update();
            }
        } catch (DataAccessException ex) {
            LOG.warn("Lock " + key + " could not be released; it expires by itself: " + ex.getMessage());
        }
    }

    /**
     * @param key Anahtar (öneksiz)
     * @return Kilit şu an Redis'te tutuluyorsa true; Redis okunamazsa false
     */
    public boolean isHeld(String key) {
        try {
            return Boolean.TRUE.equals(redis.hasKey(keyPrefix + key));
        } catch (DataAccessException ex) {
            LOG.warn("Redis lock " + key + " could not be read: " + ex.getMessage());

            return false;
        }
    }
}
