package com.matchforecast.backendv2.forecasts;

import java.time.Duration;
import java.util.concurrent.locks.ReentrantLock;

import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.locks.DistributedLock;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.stereotype.Component;

/**
 * Aynı maçın tahmini aynı anda bir kez üretilsin (v1'deki LockFixtureAsync); v1 ile aynı kilit kullanılır, iki sürüm de aynı maç için AI'ı ayrı ayrı çağırmaz.
 * - Süreç içi: sabit sayıda kilit (maç numarasına göre); aynı sunucudaki istekler Redis'e gitmeden burada sıraya girer.
 * - Süreçler arası: forecast:lock:{maç}. Başkasındaysa saniyede bir denenir; en fazla kilidin süresi kadar beklenir, sonra kilitsiz devam edilir.
 * - Redis'e de veritabanına da ulaşılamazsa yalnızca süreç içi kilit uygulanır.
 */
@Component
public class ForecastLock {

    // Üretim (eksik oyuncu araması + AI + API-Football) bu süreyi aşmamalı; v1'deki FixtureLockTtl ile aynı.
    static final Duration TTL = Duration.ofMinutes(5);

    private static final Log LOG = LogFactory.getLog(ForecastLock.class);

    private final ReentrantLock[] gates = new ReentrantLock[64];
    private final DistributedLock locks;
    private final Duration poll;
    private final int maxPolls;

    /**
     * Alınmış kilit; kapatılınca bırakılır.
     */
    public interface Held extends AutoCloseable {

        @Override
        void close();
    }

    /**
     * @param locks Sürümler arası kilit
     */
    @Autowired
    public ForecastLock(DistributedLock locks) {
        this(locks, Duration.ofSeconds(1), (int) TTL.toSeconds());
    }

    ForecastLock(DistributedLock locks, Duration poll, int maxPolls) {
        this.locks = locks;
        this.poll = poll;
        this.maxPolls = maxPolls;
        for (int i = 0; i < gates.length; i++) {
            gates[i] = new ReentrantLock();
        }
    }

    /**
     * @param fixtureId Maç numarası
     * @return Kilit; try-with-resources ile kullanılır
     */
    public Held lock(int fixtureId) {
        ReentrantLock gate = gates[Math.floorMod(fixtureId, gates.length)];
        gate.lock();
        try {
            String key = V1Keys.FORECAST_LOCK + fixtureId;
            DistributedLock.Lease lease = acquire(key, fixtureId);

            return () -> {
                try {
                    if (lease.acquired()) {
                        locks.release(key, lease);
                    }
                } finally {
                    gate.unlock();
                }
            };
        } catch (RuntimeException ex) {
            gate.unlock();
            throw ex;
        }
    }

    private DistributedLock.Lease acquire(String key, int fixtureId) {
        DistributedLock.Lease lease = locks.acquire(key, TTL, true);
        for (int i = 0; i < maxPolls && !lease.acquired(); i++) {
            try {
                Thread.sleep(poll.toMillis());
            } catch (InterruptedException ex) {
                Thread.currentThread().interrupt();
                throw new IllegalStateException("Waiting for the forecast lock of fixture " + fixtureId + " was interrupted.", ex);
            }

            lease = locks.acquire(key, TTL, true);
        }

        if (!lease.acquired()) {
            LOG.warn("Forecast lock of fixture " + fixtureId + " is still held after " + TTL + "; continuing without it.");
        }

        return lease;
    }
}
