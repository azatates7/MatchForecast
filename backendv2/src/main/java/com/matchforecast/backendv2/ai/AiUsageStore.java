package com.matchforecast.backendv2.ai;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneId;

import com.matchforecast.backendv2.config.AiProperties;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.dao.DataAccessException;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * AI çağrılarının kaydı (ai_usages); v1'deki AiUsageStore ile aynı tablo ve aynı maliyet hesabı.
 * V1 ve v2 aynı tabloya yazdığı için yönetim panelindeki AI kullanım / maliyet raporu ve günlük çağrı sınırı iki API'nin çağrılarını birlikte sayar.
 */
@Service
public class AiUsageStore {

    public static final String PURPOSE_FORECAST = "Forecast";
    public static final String PURPOSE_ABSENCES = "Absences";
    public static final String PURPOSE_SECOND_HALF = "SecondHalf";

    private static final ZoneId ISTANBUL = ZoneId.of("Europe/Istanbul");
    private static final BigDecimal MILLION = BigDecimal.valueOf(1_000_000);
    private static final Log LOG = LogFactory.getLog(AiUsageStore.class);

    private final JdbcClient jdbc;
    private final AiProperties properties;
    private final Clock clock;

    /**
     * @param jdbc JDBC istemcisi
     * @param properties AI ayarları (fiyatlar)
     * @param clock Saat
     */
    public AiUsageStore(JdbcClient jdbc, AiProperties properties, Clock clock) {
        this.jdbc = jdbc;
        this.properties = properties;
        this.clock = clock;
    }

    /**
     * Gemini ile yapılan çağrıyı kaydeder. Kayıt yazılamazsa yalnızca loglanır (fail-open): çağrı akışı etkilenmez.
     *
     * @param fixtureId Maç numarası
     * @param purpose Forecast / Absences / SecondHalf
     * @param completion Cevap; çağrı başarısızsa null
     * @param failedStatusCode Başarısız çağrıda sağlayıcının HTTP durumu
     * @param duration Süre
     */
    public void record(int fixtureId, String purpose, AiCompletion completion, Integer failedStatusCode, Duration duration) {
        AiProperties.Gemini gemini = properties.gemini();
        Integer inputTokens = completion == null ? null : completion.inputTokens();
        Integer outputTokens = completion == null ? null : completion.outputTokens();
        BigDecimal cost = cost(inputTokens, gemini.inputPricePer1M()).add(cost(outputTokens, gemini.outputPricePer1M()));

        try {
            jdbc.sql("""
                    insert into matchforecast.ai_usages
                        (fixture_id, purpose, provider, model, success, status_code, input_tokens, output_tokens, search_queries,
                         duration_ms, estimated_cost_usd, created_at)
                    values
                        (:fixtureId, :purpose, :provider, :model, :success, :statusCode, :inputTokens, :outputTokens, 0,
                         :durationMs, :cost, :createdAt)
                    """)
                .param("fixtureId", fixtureId)
                .param("purpose", purpose)
                .param("provider", GeminiClient.PROVIDER)
                .param("model", gemini.model())
                .param("success", completion != null)
                .param("statusCode", failedStatusCode)
                .param("inputTokens", inputTokens)
                .param("outputTokens", outputTokens)
                .param("durationMs", (int) Math.min(duration.toMillis(), Integer.MAX_VALUE))
                .param("cost", cost)
                .param("createdAt", OffsetDateTime.now(clock.withZone(ISTANBUL)))
                .update();
        } catch (DataAccessException ex) {
            LOG.warn("AI usage for fixture " + fixtureId + " could not be recorded: " + ex.getMessage());
        }
    }

    /**
     * Bugün (İstanbul takvimi) yapılan AI çağrısı sayısı: araştırma, tahmin ve ikinci yarı, başarısızlar dahil; iki API birlikte.
     *
     * @return Çağrı sayısı
     */
    public int callsToday() {
        OffsetDateTime startOfDay = LocalDate.now(clock.withZone(ISTANBUL)).atStartOfDay(ISTANBUL).toOffsetDateTime();

        return jdbc.sql("select count(*) from matchforecast.ai_usages where created_at >= :startOfDay")
            .param("startOfDay", startOfDay)
            .query(Long.class)
            .single()
            .intValue();
    }

    /**
     * Fiyatlar 1M token başına USD; v1'deki Cost ile aynı yuvarlama (6 basamak).
     *
     * @param tokens Token sayısı
     * @param pricePer1M 1M token fiyatı
     * @return Maliyet
     */
    static BigDecimal cost(Integer tokens, BigDecimal pricePer1M) {
        if (tokens == null || tokens <= 0 || pricePer1M == null || pricePer1M.signum() <= 0) {
            return BigDecimal.ZERO.setScale(6);
        }

        return BigDecimal.valueOf(tokens).multiply(pricePer1M).divide(MILLION, 6, RoundingMode.HALF_EVEN);
    }
}