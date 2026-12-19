package com.matchforecast.backendv2.messaging;

import java.nio.charset.StandardCharsets;
import java.time.OffsetDateTime;
import java.util.Map;

import com.matchforecast.backendv2.messaging.ForecastMessages.InvalidMessageException;
import com.matchforecast.backendv2.messaging.ForecastMessages.RequestInfo;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.amqp.AmqpRejectAndDontRequeueException;
import org.springframework.amqp.ImmediateRequeueAmqpException;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.rabbit.annotation.RabbitListener;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Kuyruktaki tahminleri veritabanına yazar; v1'deki ForecastPersistenceConsumer'ın karşılığı.
 * Teslim garantisi: at-least-once. Mesaj yalnızca kayıt başarılı olunca onaylanır (ack); uygulama arada kapanırsa mesaj tekrar gelir, kayıt idempotent olduğu için sorun olmaz.
 * Hata yönetimi:
 * - Bozuk mesaj (JSON okunamıyor, maç bilgisi yok): tekrar denemek işe yaramaz, doğrudan DLQ'ya.
 * - DB hatası: MAX_ATTEMPTS kez artan beklemeyle denenir, olmazsa DLQ'ya.
 * DLQ'ya taşımayı RabbitMQ yapar (mesaj reddedilince dead-letter exchange); v1'deki gibi "DLQ'ya yazılamadı" durumu yoktur.
 * Tek tüketici (concurrency 1): aynı maçın mesajları sırayla işlenir (v1'de aynı partition).
 */
@Component
public class ForecastPersistenceListener {

    static final int MAX_ATTEMPTS = 3;

    private static final Log LOG = LogFactory.getLog(ForecastPersistenceListener.class);

    private final ForecastPersistence persistence;
    private final JsonMapper json;

    /**
     * @param persistence DB yazımı
     * @param json JSON eşleyici
     */
    public ForecastPersistenceListener(ForecastPersistence persistence, JsonMapper json) {
        this.persistence = persistence;
        this.json = json;
    }

    /**
     * Event-type başlığına göre: ForecastViewed → görüntüleme satırı; diğerleri → tahmin + üretim satırı.
     *
     * @param message Kuyruktaki mesaj
     */
    @RabbitListener(queues = ForecastMessaging.QUEUE, concurrency = "1")
    public void onMessage(Message message) {
        Map<String, Object> headers = message.getMessageProperties().getHeaders();
        String body = new String(message.getBody(), StandardCharsets.UTF_8);
        RequestInfo request = ForecastMessages.readRequest(headers, OffsetDateTime.now());
        boolean isView = ForecastMessaging.FORECAST_VIEWED.equals(ForecastMessages.header(headers, ForecastMessaging.EVENT_TYPE_HEADER));

        Runnable persist;
        int fixtureId;
        try {
            if (isView) {
                ForecastMessages.ForecastViewPayload view = ForecastMessages.readView(body, json);
                if (request == null) {
                    throw new InvalidMessageException("Forecast view message has no request-id header.");
                }

                fixtureId = view.fixtureId();
                persist = () -> persistence.saveView(view.fixtureId(), view.kickoff(), request);
            } else {
                ForecastMessages.ForecastPayload payload = ForecastMessages.readForecast(body, json);
                String aiProvider = valueOr(ForecastMessages.header(headers, ForecastMessaging.AI_PROVIDER_HEADER), "unknown");
                String aiModel = valueOr(ForecastMessages.header(headers, ForecastMessaging.AI_MODEL_HEADER), "unknown");
                fixtureId = payload.match().id();
                persist = () -> persistence.saveForecast(payload, body, aiProvider, aiModel, request);
            }
        } catch (InvalidMessageException ex) {
            LOG.error("Invalid forecast message; moving to DLQ. " + ex.getMessage());

            throw new AmqpRejectAndDontRequeueException(ex.getMessage(), ex);
        }

        for (int attempt = 1; ; attempt++) {
            try {
                persist.run();

                return;
            } catch (RuntimeException ex) {
                if (attempt >= MAX_ATTEMPTS) {
                    LOG.error("Forecast message for fixture " + fixtureId + " could not be saved after " + attempt + " attempts; moving to DLQ.", ex);

                    throw new AmqpRejectAndDontRequeueException("Persist failed", ex);
                }

                LOG.warn("Saving forecast message for fixture " + fixtureId + " failed (attempt " + attempt + "/" + MAX_ATTEMPTS + ").", ex);
                sleep(2000L * attempt);
            }
        }
    }

    /**
     * @param value Değer
     * @param fallback Boşsa kullanılacak değer
     * @return Değer veya fallback
     */
    private static String valueOr(String value, String fallback) {
        return value == null || value.isBlank() ? fallback : value;
    }

    /**
     * Denemeler arası bekleme; kapanış sırasında kesilirse mesaj DLQ'ya değil kuyruğa geri döner ve tekrar gelir.
     *
     * @param millis Süre
     */
    private static void sleep(long millis) {
        try {
            Thread.sleep(millis);
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();

            throw new ImmediateRequeueAmqpException("Interrupted while retrying", ex);
        }
    }
}