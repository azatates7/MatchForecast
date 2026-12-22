package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.LocalDate;
import java.time.temporal.ChronoUnit;
import java.util.List;

import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.AbsencesProperties;
import com.matchforecast.backendv2.forecasts.absences.AbsenceResearcher;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Component;
import tools.jackson.databind.DeserializationFeature;
import tools.jackson.databind.MapperFeature;
import tools.jackson.databind.PropertyNamingStrategies;
import tools.jackson.databind.json.JsonMapper;

/**
 * Maçın eksik oyuncu raporu; v1'deki GetAsync ile aynı zamanlama ve önbellek kuralları. Redis anahtarları ve JSON biçimi v1 ile ortaktır: birinin araştırdığı maçı diğeri yeniden aramaz.
 * - Absences__Enabled kapalıysa => Unavailable. Maç gününe Absences__PreliminaryDaysAhead günden fazla varsa => Pending.
 * - Hazır rapor varsa o kullanılır ve API-Football'un güncel eksik listesiyle tamamlanır (AbsenceResearcher.supplement).
 * - Rapor yoksa JobsV2__AbsenceResearch açıkken v2 arar: maç günü "absences:v1:{id}", daha önce "absences:v1:pre:{id}" (ön bilgi, maç günü yeniden aranır).
 *   Kapalıyken aramayı v1 yapar; maç günü raporu yoksa ön bilgi okunur, o da yoksa Unavailable.
 * - Başarısız arama 15 dk önbelleğe alınır (ücretli aramayı tekrarlamamak için).
 * - Fail-open: hiçbir hata tahmin akışını durdurmaz.
 */
@Component
public class AbsenceReports {

    private static final Log LOG = LogFactory.getLog(AbsenceReports.class);

    // V1'de maç günü bir saat önce başlar (MatchDay.Lead): 23:00'ten sonra ertesi günün maçları "maç günü" sayılır.
    private static final Duration MATCH_DAY_LEAD = Duration.ofHours(1);

    private static final Duration FAILURE_TTL = Duration.ofMinutes(15);

    /*
     * V1'in önbelleği .NET'in varsayılan JSON biçiminde (PascalCase alan adları); büyük / küçük harfe duyarsız okunur, v1 de okuyabilsin diye PascalCase yazılır.
     */
    private static final JsonMapper V1_JSON = JsonMapper.builder()
        .propertyNamingStrategy(PropertyNamingStrategies.UPPER_CAMEL_CASE)
        .enable(MapperFeature.ACCEPT_CASE_INSENSITIVE_PROPERTIES)
        .disable(DeserializationFeature.FAIL_ON_UNKNOWN_PROPERTIES)
        .build();

    private final StringRedisTemplate redis;
    private final Clock clock;
    private final String keyPrefix;
    private final AbsencesProperties options;
    private final AbsenceResearcher researcher;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param clock Saat
     * @param redisInstanceName V1'in Redis öneki
     * @param options Araştırma ayarları
     * @param researcher Google aramalı araştırma
     */
    public AbsenceReports(StringRedisTemplate redis, Clock clock, @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                          AbsencesProperties options, AbsenceResearcher researcher) {
        this.redis = redis;
        this.clock = clock;
        this.keyPrefix = redisInstanceName;
        this.options = options;
        this.researcher = researcher;
    }

    /**
     * Maçın raporu; hiçbir zaman exception fırlatmaz.
     *
     * @param match Maç
     * @return Rapor
     */
    public AbsenceReport get(MatchSummary match) {
        if (!options.enabled()) {
            return AbsenceReport.unavailable();
        }

        LocalDate matchDay = match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
        LocalDate today = clock.instant().plus(MATCH_DAY_LEAD).atZone(MatchProvider.ISTANBUL).toLocalDate();
        long daysAhead = ChronoUnit.DAYS.between(today, matchDay);
        if (daysAhead > 0 && daysAhead > options.preliminaryDaysAhead()) {
            return AbsenceReport.pending();
        }

        boolean preliminary = daysAhead > 0;
        String matchDayKey = keyPrefix + V1Keys.ABSENCES_MATCH_DAY + match.id();
        String preliminaryKey = keyPrefix + V1Keys.ABSENCES_PRELIMINARY + match.id();
        if (!researcher.isEnabled()) {
            AbsenceReport ready = read(matchDayKey);
            AbsenceReport report = ready != null ? ready : read(preliminaryKey);

            return report == null ? AbsenceReport.unavailable() : researcher.supplement(match, report);
        }

        String key = preliminary ? preliminaryKey : matchDayKey;
        AbsenceReport cached = read(key);
        if (cached != null) {
            return researcher.supplement(match, cached);
        }

        AbsenceReport report = AbsenceReport.unavailable();
        Duration ttl = FAILURE_TTL;
        if (!researcher.monthlyLimitReached()) {
            try {
                report = researcher.search(match, (int) Math.max(0, daysAhead));
                ttl = preliminary ? preliminaryTtl(matchDay, options, clock.instant()) : Duration.ofMinutes(Math.max(1, options.cacheMinutes()));
            } catch (RuntimeException ex) {
                LOG.warn("Absences for fixture " + match.id() + " could not be researched; forecasting without them.", ex);
            }
        }

        write(key, report, ttl);

        return report;
    }

    /**
     * Maçın raporlarını siler ("Yeniden analiz et" eksikleri yeniden arasın).
     * V2'de araştırma kapalıysa silinmez: yenisi aranamaz, v1'in hazır raporu kaybolurdu.
     *
     * @param fixtureId Maç numarası
     */
    public void evict(int fixtureId) {
        if (!options.enabled() || !researcher.isEnabled()) {
            return;
        }

        try {
            redis.delete(List.of(keyPrefix + V1Keys.ABSENCES_MATCH_DAY + fixtureId, keyPrefix + V1Keys.ABSENCES_PRELIMINARY + fixtureId));
        } catch (RuntimeException ex) {
            LOG.warn("Absence reports for fixture " + fixtureId + " could not be deleted: " + ex.getMessage());
        }
    }

    /**
     * @param matchDay Maç günü
     * @param options Araştırma ayarları
     * @param now Şimdi
     * @return Ön bilginin önbellek süresi: PreliminaryCacheHours, en geç maç gününün başına (00:00) kadar; en az 1 dk
     */
    static Duration preliminaryTtl(LocalDate matchDay, AbsencesProperties options, Instant now) {
        Duration ttl = Duration.ofHours(Math.max(1, options.preliminaryCacheHours()));
        Duration untilMatchDay = Duration.between(now, matchDay.atStartOfDay(MatchProvider.ISTANBUL).toInstant());
        ttl = untilMatchDay.compareTo(ttl) < 0 ? untilMatchDay : ttl;

        return ttl.compareTo(Duration.ofMinutes(1)) < 0 ? Duration.ofMinutes(1) : ttl;
    }

    private AbsenceReport read(String key) {
        try {
            String json = redis.opsForValue().get(key);
            AbsenceReport report = json == null ? null : V1_JSON.readValue(json, AbsenceReport.class);

            return report == null || report.state() == null ? null : report;
        } catch (RuntimeException ex) {
            LOG.warn("Absence report " + key + " could not be read: " + ex.getMessage());

            return null;
        }
    }

    private void write(String key, AbsenceReport report, Duration ttl) {
        try {
            redis.opsForValue().set(key, V1_JSON.writeValueAsString(report), ttl);
        } catch (RuntimeException ex) {
            LOG.warn("Absence report " + key + " could not be cached: " + ex.getMessage());
        }
    }
}
