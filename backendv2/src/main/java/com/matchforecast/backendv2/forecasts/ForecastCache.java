package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.util.Optional;

import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.AbsencesProperties;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.TeamNames;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Component;
import tools.jackson.databind.PropertyNamingStrategies;
import tools.jackson.databind.json.JsonMapper;

/**
 * V1 ile ortak tahmin önbelleği (forecast:v6:{maç}): bir sürümün ürettiği tahmini diğeri hemen görür.
 * - V1'in biçiminde yazılır (PascalCase); listedeki "analiz edildi" işareti ve günlük hak da bu kayda bakar.
 * - Redis'e ulaşılamazsa hata uygulamaya çıkmaz: okuma boş döner, yazma atlanır.
 */
@Component
public class ForecastCache {

    private static final Log LOG = LogFactory.getLog(ForecastCache.class);
    private static final Duration MIN_TTL = Duration.ofMinutes(1);

    private final StringRedisTemplate redis;
    private final JsonMapper v1Json;
    private final ForecastJson reader;
    private final Clock clock;
    private final AbsencesProperties absences;
    private final String keyPrefix;
    private final Duration maxTtl;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param json Uygulamanın JSON eşleyicisi
     * @param clock Saat
     * @param absences Araştırma ayarları (önbellek süreleri)
     * @param redisInstanceName V1'in Redis öneki
     * @param cacheMinutes V1'deki Ai:CacheMinutes
     */
    public ForecastCache(StringRedisTemplate redis, JsonMapper json, Clock clock, AbsencesProperties absences,
                         @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                         @Value("${Ai__CacheMinutes:1440}") int cacheMinutes) {
        this.redis = redis;
        this.v1Json = json.rebuild().propertyNamingStrategy(PropertyNamingStrategies.UPPER_CAMEL_CASE).build();
        this.reader = new ForecastJson(v1Json);
        this.clock = clock;
        this.absences = absences;
        this.keyPrefix = redisInstanceName + V1Keys.FORECAST;
        this.maxTtl = Duration.ofMinutes(Math.max(1, cacheMinutes));
    }

    /**
     * @param fixtureId Maç numarası
     * @return V1'in ya da v2'nin önbellekteki tahmini; yoksa ya da okunamazsa boş
     */
    public Optional<ForecastResult> get(int fixtureId) {
        try {
            String text = redis.opsForValue().get(keyPrefix + fixtureId);

            return text == null ? Optional.empty() : reader.read(TeamNames.fix(text), fixtureId);
        } catch (RuntimeException ex) {
            LOG.warn("Cached forecast of fixture " + fixtureId + " could not be read: " + ex.getMessage());

            return Optional.empty();
        }
    }

    /**
     * Yeni üretilen tahmini yazar; süre eksik oyuncu raporuna göre kısalır.
     *
     * @param forecast Tahmin
     */
    public void put(ForecastResult forecast) {
        put(forecast, ttl(forecast));
    }

    /**
     * İkinci yarı analizi eklenen tahmini yazar; süre kısalmaz (v1'deki gibi Ai:CacheMinutes).
     *
     * @param forecast Tahmin
     */
    public void putSecondHalf(ForecastResult forecast) {
        put(forecast, maxTtl);
    }

    private void put(ForecastResult forecast, Duration ttl) {
        try {
            redis.opsForValue().set(keyPrefix + forecast.match().id(), v1Json.writeValueAsString(forecast), ttl);
        } catch (RuntimeException ex) {
            LOG.warn("Forecast of fixture " + forecast.match().id() + " could not be cached: " + ex.getMessage());
        }
    }

    /**
     * V1'deki ForecastCacheTtl ile aynı kural:
     * - Pending (maç günü değil): en geç maç gününün başında (00:00) biter; maç günü tahmin eksiklerle yeniden üretilir.
     * - Preliminary (ön bilgi): ön bilginin yenilenme süresini aşmaz.
     * - Ready (maç günü): Absences:CacheMinutes'ı aşmaz.
     *
     * @param forecast Tahmin
     * @return Süre; en az 1 dakika
     */
    Duration ttl(ForecastResult forecast) {
        String state = forecast.absences() == null ? null : forecast.absences().state();
        LocalDate matchDay = forecast.match().kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
        Duration limit = maxTtl;
        if (AbsenceReport.PENDING.equals(state)) {
            limit = Duration.between(clock.instant(), matchDay.atStartOfDay(MatchProvider.ISTANBUL).toInstant());
        } else if (AbsenceReport.PRELIMINARY.equals(state)) {
            limit = AbsenceReports.preliminaryTtl(matchDay, absences, clock.instant());
        } else if (AbsenceReport.READY.equals(state)) {
            limit = Duration.ofMinutes(absences.cacheMinutes());
        }

        Duration ttl = limit.compareTo(maxTtl) < 0 ? limit : maxTtl;

        return ttl.compareTo(MIN_TTL) < 0 ? MIN_TTL : ttl;
    }
}
