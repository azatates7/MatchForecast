package com.matchforecast.backendv2.messaging;

import java.nio.charset.StandardCharsets;
import java.time.OffsetDateTime;
import java.util.Date;
import java.util.HashMap;
import java.util.Map;

import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.messaging.ForecastMessages.InvalidMessageException;
import com.matchforecast.backendv2.models.common.message.ForecastPayload;
import com.matchforecast.backendv2.models.common.message.ForecastRequestInfo;
import com.matchforecast.backendv2.models.common.message.ForecastViewPayload;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.amqp.AmqpException;
import org.springframework.amqp.ImmediateRequeueAmqpException;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageDeliveryMode;
import org.springframework.amqp.core.MessageProperties;
import org.springframework.amqp.rabbit.annotation.RabbitListener;
import org.springframework.amqp.rabbit.core.RabbitTemplate;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Kuyruktaki tahminleri veritabanına yazar; v1'deki RabbitMqPersistenceConsumer ile aynı kurallar (v1 ile aynı kuyruğu birlikte tüketir).
 * Teslim garantisi: at-least-once. Mesaj yalnızca kayıt başarılı olunca ya da DLQ'ya taşınınca onaylanır; uygulama arada kapanırsa mesaj tekrar gelir, kayıt idempotent olduğu için sorun olmaz.
 * Hata yönetimi:
 * - Bozuk mesaj (JSON okunamıyor, maç bilgisi yok): tekrar denemek işe yaramaz, doğrudan DLQ'ya.
 * - DB hatası: MAX_ATTEMPTS kez artan beklemeyle denenir, olmazsa DLQ'ya.
 * - DLQ'ya da yazılamazsa mesaj kuyruğa geri bırakılır ve biraz sonra tekrar denenir.
 * DLQ mesajı: aynı gövde, orijinal başlıklar + "error" ("TürAdı: mesaj") + "dlq-id" (v1'in DLQ sekmesi bu biçimi okur ve yeniden işleyebilir).
 * AI sağlayıcı / model başlıkta yoksa (v1'in yayınladığı mesaj) v1 gibi kendi ayarından alınır.
 * Tek tüketici (concurrency 1): aynı maçın mesajları sırayla işlenir.
 * Varsayılan kapalıdır (JobsV2__ForecastListener): kapalıyken v2 yalnızca kuyruğa yazar, kaydı v1'in tüketicisi yapar.
 */
@Component
public class ForecastPersistenceListener {

    static final int MAX_ATTEMPTS = 3;
    static final String DEFAULT_PROVIDER = "Gemini";

    private static final Log LOG = LogFactory.getLog(ForecastPersistenceListener.class);
    private static final long REQUEUE_DELAY_MILLIS = 5000;

    private final ForecastPersistence persistence;
    private final JsonMapper json;
    private final RabbitTemplate rabbit;
    private final String dlqQueue;
    private final String defaultModel;

    /**
     * @param persistence DB yazımı
     * @param json JSON eşleyici
     * @param rabbit RabbitMQ istemcisi (DLQ'ya yazmak için)
     * @param dlqQueue DLQ adı (RabbitMq__DlqQueue)
     * @param ai AI ayarları (başlıksız mesajın modeli)
     */
    public ForecastPersistenceListener(ForecastPersistence persistence, JsonMapper json, RabbitTemplate rabbit,
                                       @Value("${matchforecast.rabbitmq.dlq-queue}") String dlqQueue, AiProperties ai) {
        this.persistence = persistence;
        this.json = json;
        this.rabbit = rabbit;
        this.dlqQueue = dlqQueue;
        this.defaultModel = ai.gemini().model();
    }

    /**
     * Event-type başlığına göre: ForecastViewed => görüntüleme satırı; diğerleri => tahmin + üretim satırı.
     *
     * @param message Kuyruktaki mesaj
     */
    @RabbitListener(queues = "${matchforecast.rabbitmq.queue}", concurrency = "1",
        autoStartup = "#{${matchforecast.rabbitmq.enabled} and ${matchforecast.rabbitmq.listener-enabled}}")
    public void onMessage(Message message) {
        String error = process(message);
        if (error != null) {
            moveToDlq(message, error);
        }
    }

    /**
     * @param message Mesaj
     * @return Hata nedeni (DLQ'ya taşınmalı); kayıt başarılıysa null
     */
    String process(Message message) {
        Map<String, Object> headers = message.getMessageProperties().getHeaders();
        String body = new String(message.getBody(), StandardCharsets.UTF_8);
        ForecastRequestInfo request = ForecastMessages.readRequest(headers, OffsetDateTime.now());
        boolean isView = ForecastMessaging.FORECAST_VIEWED.equals(ForecastMessages.header(headers, ForecastMessaging.EVENT_TYPE_HEADER));

        Runnable persist;
        int fixtureId;
        try {
            if (isView) {
                ForecastViewPayload view = ForecastMessages.readView(body, json);
                if (request == null) {
                    throw new InvalidMessageException("Forecast view message has no request-id header.");
                }

                fixtureId = view.fixtureId();
                persist = () -> persistence.saveView(view.fixtureId(), view.kickoff(), request);
            } else {
                ForecastPayload payload = ForecastMessages.readForecast(body, json);
                String aiProvider = valueOr(ForecastMessages.header(headers, ForecastMessaging.AI_PROVIDER_HEADER), DEFAULT_PROVIDER);
                String aiModel = valueOr(ForecastMessages.header(headers, ForecastMessaging.AI_MODEL_HEADER), defaultModel);
                fixtureId = payload.match().id();
                persist = () -> persistence.saveForecast(payload, body, aiProvider, aiModel, request);
            }
        } catch (InvalidMessageException ex) {
            LOG.error("Invalid forecast message; moving to DLQ. " + ex.getMessage());

            return errorText(ex);
        }

        for (int attempt = 1; ; attempt++) {
            try {
                persist.run();

                return null;
            } catch (RuntimeException ex) {
                if (attempt >= MAX_ATTEMPTS) {
                    LOG.error("Forecast message for fixture " + fixtureId + " could not be saved after " + attempt + " attempts; moving to DLQ.", ex);

                    return errorText(ex);
                }

                LOG.warn("Saving forecast message for fixture " + fixtureId + " failed (attempt " + attempt + "/" + MAX_ATTEMPTS + ").", ex);
                sleep(2000L * attempt);
            }
        }
    }

    /**
     * V1'deki DlqHeaders: orijinal başlıklar (eski hata ve kimlik hariç) + yeni hata nedeni + yeni DLQ kimliği.
     *
     * @param original Orijinal başlıklar
     * @param error Hata nedeni
     * @return DLQ başlıkları
     */
    static Map<String, Object> dlqHeaders(Map<String, Object> original, String error) {
        Map<String, Object> headers = new HashMap<>(original == null ? Map.of() : original);
        headers.remove(ForecastMessaging.ERROR_HEADER);
        headers.remove(ForecastMessaging.DLQ_ID_HEADER);
        headers.put(ForecastMessaging.ERROR_HEADER, error);
        headers.put(ForecastMessaging.DLQ_ID_HEADER, ForecastMessaging.nextDlqId());

        return headers;
    }

    /**
     * @param ex Hata
     * @return "TürAdı: mesaj" (v1 ile aynı biçim)
     */
    static String errorText(Throwable ex) {
        return ex.getClass().getSimpleName() + ": " + ex.getMessage();
    }

    private void moveToDlq(Message message, String error) {
        MessageProperties properties = new MessageProperties();
        properties.setContentType(MessageProperties.CONTENT_TYPE_JSON);
        properties.setDeliveryMode(MessageDeliveryMode.PERSISTENT);
        // DLQ sekmesi kaydın zamanını bundan okur (v1 her gönderimde yazar); yoksa panelde 0001-01-01 görünür.
        properties.setTimestamp(new Date());
        dlqHeaders(message.getMessageProperties().getHeaders(), error).forEach(properties::setHeader);
        try {
            rabbit.send("", dlqQueue, new Message(message.getBody(), properties));
            LOG.warn("Message moved to RabbitMQ DLQ " + dlqQueue + ": " + error);
        } catch (AmqpException ex) {
            // Kayıt da DLQ da başarısız: kuyruğa geri bırakılır, biraz bekleyip tekrar denenir (v1 ile aynı).
            LOG.error("RabbitMQ message could not be processed or moved to DLQ; it will be retried.", ex);
            sleep(REQUEUE_DELAY_MILLIS);

            throw new ImmediateRequeueAmqpException("DLQ publish failed", ex);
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
     * Denemeler arası bekleme; kapanış sırasında kesilirse mesaj kuyruğa geri döner ve tekrar gelir.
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