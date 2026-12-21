package com.matchforecast.backendv2.messaging;

import java.util.concurrent.atomic.AtomicLong;

import org.springframework.amqp.core.Queue;
import org.springframework.amqp.core.QueueBuilder;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;

/**
 * Tahmin kaydı için RabbitMQ yapısı; v1'deki RabbitMqConnection ile birebir aynı, çünkü iki uygulama aynı broker'daki aynı kuyrukları kullanır.
 * - İki kalıcı kuyruk, argümansız (v1 QueueDeclare arguments: null): tahmin kuyruğu (RabbitMq__Queue) ve DLQ (RabbitMq__DlqQueue). Argümanlar farklı olsaydı ikinci açılan uygulamanın tanımı PRECONDITION_FAILED ile reddedilirdi.
 * - Yayın varsayılan exchange'e, routing key = kuyruk adı (v1 BasicPublish(string.Empty, queue)).
 * - DLQ'ya taşımayı tüketici yapar (dead-letter exchange yok): mesaj, orijinal başlıkları + "error" + "dlq-id" ile DLQ'ya yazılır; v1'in yönetim panelindeki DLQ sekmesi bu biçimi okur.
 * - V1 ve v2 aynı kuyruğu birlikte tüketebilir (competing consumers): iki taraf da aynı tablolara aynı idempotent kayıtla yazar.
 * Kuyruklar ilk bağlantıda tanımlanır (RabbitAdmin; varsa dokunulmaz); RabbitMQ kapalıyken (RabbitMq__Enabled=false) hiçbir bağlantı açılmaz.
 */
@Configuration
public class ForecastMessaging {

    // Başlık adları v1 ile aynı (KafkaClientFactory, RabbitMqConnection).
    public static final String EVENT_TYPE_HEADER = "event-type";
    public static final String SCHEMA_VERSION_HEADER = "schema-version";
    public static final String FIXTURE_ID_HEADER = "fixture-id";
    public static final String REQUEST_ID_HEADER = "request-id";
    public static final String INITIATED_BY_HEADER = "initiated-by";
    public static final String REQUESTED_AT_HEADER = "requested-at";
    public static final String REQUEST_KIND_HEADER = "request-kind";
    public static final String ERROR_HEADER = "error";
    public static final String DLQ_ID_HEADER = "dlq-id";
    // V1'de tüketici AI sağlayıcı / modelini kendi ayarından okur; v2 üreten taraf olarak başlıkta da gönderir (v1 yok sayar).
    public static final String AI_PROVIDER_HEADER = "ai-provider";
    public static final String AI_MODEL_HEADER = "ai-model";

    public static final String FORECAST_GENERATED = "ForecastGenerated";
    public static final String FORECAST_VIEWED = "ForecastViewed";
    public static final String SCHEMA_VERSION = "1";

    private static final AtomicLong LAST_DLQ_ID = new AtomicLong();

    /**
     * @param name Kuyruk adı (RabbitMq__Queue)
     * @return Tahmin kayıt kuyruğu
     */
    @Bean
    Queue forecastQueue(@Value("${matchforecast.rabbitmq.queue}") String name) {
        return QueueBuilder.durable(name).build();
    }

    /**
     * Mesajlar burada süresiz kalır; v1'in yönetim panelindeki DLQ sekmesinden incelenip yeniden işlenebilir.
     *
     * @param name Kuyruk adı (RabbitMq__DlqQueue)
     * @return DLQ
     */
    @Bean
    Queue forecastDeadLetterQueue(@Value("${matchforecast.rabbitmq.dlq-queue}") String name) {
        return QueueBuilder.durable(name).build();
    }

    /**
     * Yeni DLQ kaydı kimliği; v1'deki NextDlqId ile aynı kural: artan ve yeniden başlatmadan sonra da öncekilerden büyük (milisaniye × 1000'den başlar).
     *
     * @return Kimlik
     */
    public static long nextDlqId() {
        long seed = System.currentTimeMillis() * 1000;

        return LAST_DLQ_ID.updateAndGet(last -> Math.max(last + 1, seed));
    }
}