package com.matchforecast.backendv2.ai;

import java.time.Duration;

import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.dao.DataAccessException;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;

/**
 * AI çağrılarının tek giriş noktası; v1'deki ForecastService.CallAiAsync + DailyCallLimitReachedAsync.
 * - Günlük çağrı sınırı (Ai__DailyCallLimit) dolduysa yeni çağrı yapılmaz (429). Sayı ai_usages'tan okunur (iki API birlikte); okunamazsa sınır yok sayılır (fail-open).
 * - Her çağrı ölçülür ve başarılı / başarısız ai_usages'a yazılır (yönetim panelindeki maliyet raporu).
 */
@Service
public class AiCalls {

    private static final Log LOG = LogFactory.getLog(AiCalls.class);

    private final GeminiClient gemini;
    private final AiUsageStore usage;
    private final AiProperties properties;

    /**
     * @param gemini Gemini istemcisi
     * @param usage Kullanım kaydı
     * @param properties AI ayarları
     */
    public AiCalls(GeminiClient gemini, AiUsageStore usage, AiProperties properties) {
        this.gemini = gemini;
        this.usage = usage;
        this.properties = properties;
    }

    /**
     * Günlük sınırı kontrol eder, modeli çağırır ve kullanımı kaydeder.
     *
     * @param fixtureId Maç numarası (kayıt için)
     * @param purpose Forecast / Absences / SecondHalf / Ask
     * @param systemPrompt Sistem istemi
     * @param userPrompt Kullanıcı istemi
     * @param skipDailyLimit Admin'in "Yeniden analiz et"i ve kendi sınırı olan sohbet gibi sınırdan etkilenmeyen çağrılar için true
     * @return Cevap
     */
    public AiCompletion complete(int fixtureId, String purpose, String systemPrompt, String userPrompt, boolean skipDailyLimit) {
        return complete(fixtureId, purpose, systemPrompt, userPrompt, skipDailyLimit, null);
    }

    /**
     * Bu çağrıya özel düşünme seviyesiyle aynı işlem.
     *
     * @param fixtureId Maç numarası (kayıt için)
     * @param purpose Forecast / Absences / SecondHalf / Ask
     * @param systemPrompt Sistem istemi
     * @param userPrompt Kullanıcı istemi
     * @param skipDailyLimit Sınırdan etkilenmeyen çağrılar için true
     * @param thinkingLevel Düşünme seviyesi; boşsa Ai__Gemini__ThinkingLevel
     * @return Cevap
     */
    public AiCompletion complete(int fixtureId, String purpose, String systemPrompt, String userPrompt, boolean skipDailyLimit, String thinkingLevel) {
        if (!skipDailyLimit) {
            ensureDailyLimit();
        }

        long started = System.nanoTime();
        try {
            AiCompletion completion = thinkingLevel == null || thinkingLevel.isBlank()
                ? gemini.complete(systemPrompt, userPrompt)
                : gemini.complete(systemPrompt, userPrompt, thinkingLevel);
            usage.record(fixtureId, purpose, completion, null, Duration.ofNanos(System.nanoTime() - started));

            return completion;
        } catch (AiException ex) {
            // Sağlayıcının gerçek kodu (ör. 429) kaydedilir; kullanıcıya dönen kod farklı olabilir (429 => 503).
            Integer status = ex.getUpstreamStatus() != null ? ex.getUpstreamStatus() : Integer.valueOf(ex.getStatus().value());
            usage.record(fixtureId, purpose, null, status, Duration.ofNanos(System.nanoTime() - started));

            throw ex;
        }
    }

    /**
     * Sınır dolduysa hata verir; tahmin üretimi ücretli araştırmadan önce de sorar.
     *
     * @throws AiException Günlük çağrı sınırı dolduysa (429)
     */
    public void ensureDailyLimit() {
        if (dailyLimitReached()) {
            throw new AiException(HttpStatus.TOO_MANY_REQUESTS, Lang.t(
                "Bugünkü AI analiz kapasitesi doldu. Hazır tahminler görünmeye devam eder; yeni analizler yarın açılır.",
                "Today's AI analysis capacity has been reached. Ready forecasts remain available; new analyses open tomorrow."), null);
        }
    }

    /**
     * @return Günlük çağrı sınırına ulaşıldıysa true
     */
    public boolean dailyLimitReached() {
        int limit = properties.dailyCallLimit();
        if (limit <= 0) {
            return false;
        }

        try {
            return usage.callsToday() >= limit;
        } catch (DataAccessException ex) {
            LOG.warn("Today's AI call count could not be read; continuing without the daily limit: " + ex.getMessage());

            return false;
        }
    }
}