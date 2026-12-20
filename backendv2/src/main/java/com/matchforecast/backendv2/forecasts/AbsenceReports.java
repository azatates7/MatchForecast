package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.temporal.ChronoUnit;

import com.matchforecast.backendv2.forecasts.engine.AbsenceReport;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Component;
import tools.jackson.databind.DeserializationFeature;
import tools.jackson.databind.MapperFeature;
import tools.jackson.databind.json.JsonMapper;

/**
 * Maçın eksik oyuncu raporu: v1'in Gemini + Google aramasıyla ürettiği ve Redis'te tuttuğu rapor okunur (aynı anahtarlar).
 * V1'in gece işi o günün maçlarını, v1'deki her tahmin de kendi maçını araştırır; v2 ek arama ücreti ödemeden aynı bilgiyi kullanır.
 * Araştırmanın kendisi v2'ye v1 kapatılmadan önce taşınacak; o zamana kadar raporu olmayan maç "Unavailable" ile üretilir.
 * - Absences__Enabled kapalıysa (v1'in app_settings değeri) → Unavailable (v1 de aramaz).
 * - Maç gününe Absences__PreliminaryDaysAhead günden fazla varsa → Pending (v1 de aramaz).
 * - Önce maç günü raporu ("absences:v1:{id}"), yoksa ön bilgi ("absences:v1:pre:{id}") okunur.
 * - Fail-open: Redis'e ulaşılamaz ya da rapor okunamazsa Unavailable; tahmin akışı durmaz.
 */
@Component
public class AbsenceReports {

    private static final Log LOG = LogFactory.getLog(AbsenceReports.class);

    // V1'de maç günü bir saat önce başlar (MatchDay.Lead): 23:00'ten sonra ertesi günün maçları "maç günü" sayılır.
    private static final Duration MATCH_DAY_LEAD = Duration.ofHours(1);

    /*
     * V1'in önbelleği .NET'in varsayılan JSON biçiminde (PascalCase alan adları); alan adları büyük / küçük harfe duyarsız okunur. V1'in v2'de olmayan alanları (seriler, kilit oyuncular vb.) atlanır.
     */
    private static final JsonMapper V1_JSON = JsonMapper.builder()
        .enable(MapperFeature.ACCEPT_CASE_INSENSITIVE_PROPERTIES)
        .disable(DeserializationFeature.FAIL_ON_UNKNOWN_PROPERTIES)
        .build();

    private final StringRedisTemplate redis;
    private final Clock clock;
    private final String keyPrefix;
    private final boolean enabled;
    private final int preliminaryDaysAhead;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param clock Saat
     * @param redisInstanceName V1'in Redis öneki
     * @param enabled Araştırma açık mı (v1'in Absences:Enabled ayarı)
     * @param preliminaryDaysAhead Maç gününden en fazla bu kadar gün önce ön bilgi aranır
     */
    public AbsenceReports(StringRedisTemplate redis, Clock clock, @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                          @Value("${Absences__Enabled:false}") boolean enabled,
                          @Value("${Absences__PreliminaryDaysAhead:2}") int preliminaryDaysAhead) {
        this.redis = redis;
        this.clock = clock;
        this.keyPrefix = redisInstanceName + "absences:v1:";
        this.enabled = enabled;
        this.preliminaryDaysAhead = preliminaryDaysAhead;
    }

    /**
     * Maçın raporu; hiçbir zaman exception fırlatmaz.
     *
     * @param match Maç
     * @return Rapor
     */
    public AbsenceReport get(MatchSummary match) {
        if (!enabled) {
            return AbsenceReport.unavailable();
        }

        LocalDate matchDay = match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
        LocalDate today = clock.instant().plus(MATCH_DAY_LEAD).atZone(MatchProvider.ISTANBUL).toLocalDate();
        long daysAhead = ChronoUnit.DAYS.between(today, matchDay);
        if (daysAhead > 0 && daysAhead > preliminaryDaysAhead) {
            return AbsenceReport.pending();
        }

        try {
            String json = redis.opsForValue().get(keyPrefix + match.id());
            if (json == null) {
                json = redis.opsForValue().get(keyPrefix + "pre:" + match.id());
            }

            AbsenceReport report = json == null ? null : V1_JSON.readValue(json, AbsenceReport.class);
            if (report == null || report.state() == null) {
                return AbsenceReport.unavailable();
            }

            return report;
        } catch (RuntimeException ex) {
            LOG.warn("Absence report for fixture " + match.id() + " could not be read; forecasting without it: " + ex.getMessage());

            return AbsenceReport.unavailable();
        }
    }
}