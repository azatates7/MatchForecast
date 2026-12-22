package com.matchforecast.backendv2.messaging;

import java.nio.charset.StandardCharsets;
import java.time.OffsetDateTime;
import java.util.Date;
import java.util.Map;
import java.util.UUID;

import com.matchforecast.backendv2.models.common.message.ForecastPayload;
import com.matchforecast.backendv2.models.common.message.ForecastRequestInfo;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.amqp.AmqpException;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageDeliveryMode;
import org.springframework.amqp.core.MessageProperties;
import org.springframework.amqp.rabbit.core.RabbitTemplate;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.stereotype.Service;
import tools.jackson.databind.json.JsonMapper;

/**
 * Üretilen tahmini ve görüntülemeyi kuyruğa yazar; v1'deki RabbitMqForecastPublisher ile aynı kuyruk, başlıklar ve gövde.
 * - Gönderim, RabbitMQ'nun onayı (publisher confirm) gelene kadar bekler; onay = mesaj broker'da kalıcı (v1'deki acks=all).
 * - Fallback: RabbitMQ kapalıysa (RabbitMq__Enabled=false) veya onay gelmezse tahmin doğrudan veritabanına yazılır; o da başarısız olursa hata çağırana çıkar.
 */
@Service
public class ForecastPublisher {

    private static final Log LOG = LogFactory.getLog(ForecastPublisher.class);
    private static final long CONFIRM_TIMEOUT_MILLIS = 5000;

    private final RabbitTemplate rabbit;
    private final ForecastPersistence persistence;
    private final JsonMapper json;
    private final boolean enabled;
    private final String queue;

    /**
     * @param rabbit RabbitMQ istemcisi
     * @param persistence Doğrudan DB yazımı (fallback)
     * @param json JSON eşleyici
     * @param enabled RabbitMq__Enabled
     * @param queue Tahmin kuyruğu (RabbitMq__Queue; v1 ile aynı)
     */
    public ForecastPublisher(RabbitTemplate rabbit, ForecastPersistence persistence, JsonMapper json,
                             @Value("${matchforecast.rabbitmq.enabled:false}") boolean enabled, @Value("${matchforecast.rabbitmq.queue}") String queue) {
        this.rabbit = rabbit;
        this.persistence = persistence;
        this.json = json;
        this.enabled = enabled;
        this.queue = queue;
    }

    /**
     * Üretilen tahmini yayınlar.
     *
     * @param resultJson ForecastResult JSON'u (camelCase, v1 ile aynı biçim)
     * @param aiProvider AI sağlayıcı
     * @param aiModel AI modeli
     * @param request İşlem bilgisi; yoksa null
     */
    public void publishForecast(String resultJson, String aiProvider, String aiModel, ForecastRequestInfo request) {
        // Bozuk gövde kuyruğa hiç girmesin; fallback da aynı alanlara ihtiyaç duyar.
        ForecastPayload payload = ForecastMessages.readForecast(resultJson, json);
        MessageProperties properties = properties(ForecastMessaging.FORECAST_GENERATED, payload.match().id(), request);
        properties.setHeader(ForecastMessaging.AI_PROVIDER_HEADER, aiProvider);
        properties.setHeader(ForecastMessaging.AI_MODEL_HEADER, aiModel);

        if (!send(new Message(resultJson.getBytes(StandardCharsets.UTF_8), properties), payload.match().id())) {
            persistence.saveForecast(payload, resultJson, aiProvider, aiModel, request);
        }
    }

    /**
     * Hazır tahminin görüntülenmesini yayınlar (yalnızca işlem satırı yazılır).
     *
     * @param fixtureId Maç numarası
     * @param kickoff Başlama zamanı
     * @param request İşlem bilgisi
     */
    public void publishView(int fixtureId, OffsetDateTime kickoff, ForecastRequestInfo request) {
        byte[] body = json.writeValueAsBytes(Map.of("fixtureId", fixtureId, "kickoff", kickoff));
        if (!send(new Message(body, properties(ForecastMessaging.FORECAST_VIEWED, fixtureId, request)), fixtureId)) {
            persistence.saveView(fixtureId, kickoff, request);
        }
    }

    /**
     * Mesajı gönderir ve broker onayını bekler.
     *
     * @param message Mesaj
     * @param fixtureId Log için maç numarası
     * @return Onaylandıysa true; RabbitMQ kapalı veya ulaşılamıyorsa false
     */
    private boolean send(Message message, int fixtureId) {
        if (!enabled) {
            return false;
        }

        try {
            rabbit.invoke(operations -> {
                // V1 gibi varsayılan exchange: routing key = kuyruk adı.
                operations.send("", queue, message);
                operations.waitForConfirmsOrDie(CONFIRM_TIMEOUT_MILLIS);

                return true;
            });

            return true;
        } catch (AmqpException ex) {
            LOG.warn("Forecast message for fixture " + fixtureId + " could not be published to RabbitMQ; writing directly to the database.", ex);

            return false;
        }
    }

    /**
     * V1 ile aynı başlıklar.
     *
     * @param eventType ForecastGenerated / ForecastViewed
     * @param fixtureId Maç numarası (v1'in DLQ sekmesi bu başlığı gösterir)
     * @param request İşlem bilgisi; yoksa null
     * @return Mesaj özellikleri
     */
    private static MessageProperties properties(String eventType, int fixtureId, ForecastRequestInfo request) {
        MessageProperties properties = new MessageProperties();
        properties.setContentType(MessageProperties.CONTENT_TYPE_JSON);
        properties.setContentEncoding(StandardCharsets.UTF_8.name());
        properties.setDeliveryMode(MessageDeliveryMode.PERSISTENT);
        properties.setTimestamp(new Date());
        properties.setHeader(ForecastMessaging.EVENT_TYPE_HEADER, eventType);
        properties.setHeader(ForecastMessaging.SCHEMA_VERSION_HEADER, ForecastMessaging.SCHEMA_VERSION);
        properties.setHeader(ForecastMessaging.FIXTURE_ID_HEADER, fixtureId);
        properties.setMessageId(UUID.randomUUID().toString());
        if (request != null) {
            properties.setHeader(ForecastMessaging.REQUEST_ID_HEADER, request.uniqueId().toString());
            properties.setHeader(ForecastMessaging.INITIATED_BY_HEADER, request.initiatedBy());
            properties.setHeader(ForecastMessaging.REQUESTED_AT_HEADER, request.requestedAt().toString());
            properties.setHeader(ForecastMessaging.REQUEST_KIND_HEADER, request.kind());
        }

        return properties;
    }
}