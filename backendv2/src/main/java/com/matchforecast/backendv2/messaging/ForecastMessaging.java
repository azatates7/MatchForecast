package com.matchforecast.backendv2.messaging;

import org.springframework.amqp.core.Binding;
import org.springframework.amqp.core.BindingBuilder;
import org.springframework.amqp.core.DirectExchange;
import org.springframework.amqp.core.ExchangeBuilder;
import org.springframework.amqp.core.Queue;
import org.springframework.amqp.core.QueueBuilder;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;

/**
 * Tahmin kaydı için RabbitMQ yapısı; v1'deki Kafka topic + DLQ topic'inin karşılığı.
 * Akış: yayıncı → "matchforecast.forecast" exchange → "matchforecast.forecast.generated" kuyruğu → ForecastPersistenceListener → DB.
 * Tüketici mesajı reddederse (bozuk mesaj veya denemeler bitti) RabbitMQ mesajı dead-letter exchange üzerinden DLQ kuyruğuna taşır.
 * Kuyruklar ilk bağlantıda otomatik oluşturulur (RabbitAdmin); RabbitMQ kapalıyken (RabbitMq__Enabled=false) hiçbir bağlantı açılmaz.
 */
@Configuration
public class ForecastMessaging {

    public static final String EXCHANGE = "matchforecast.forecast";
    public static final String QUEUE = "matchforecast.forecast.generated";
    public static final String ROUTING_KEY = "forecast.generated";
    public static final String DEAD_LETTER_EXCHANGE = "matchforecast.forecast.dlx";
    public static final String DEAD_LETTER_QUEUE = "matchforecast.forecast.generated.dlq";
    public static final String DEAD_LETTER_ROUTING_KEY = "forecast.generated.dlq";

    // Başlık adları v1'deki Kafka başlıklarıyla aynı (KafkaClientFactory).
    public static final String EVENT_TYPE_HEADER = "event-type";
    public static final String SCHEMA_VERSION_HEADER = "schema-version";
    public static final String REQUEST_ID_HEADER = "request-id";
    public static final String INITIATED_BY_HEADER = "initiated-by";
    public static final String REQUESTED_AT_HEADER = "requested-at";
    public static final String REQUEST_KIND_HEADER = "request-kind";
    // V1'de tüketici AI sağlayıcı / modelini kendi ayarından okur; v2'de üreten taraf başlıkta gönderir.
    public static final String AI_PROVIDER_HEADER = "ai-provider";
    public static final String AI_MODEL_HEADER = "ai-model";

    public static final String FORECAST_GENERATED = "ForecastGenerated";
    public static final String FORECAST_VIEWED = "ForecastViewed";
    public static final String SCHEMA_VERSION = "1";

    /**
     * @return Tahmin olaylarının yayınlandığı exchange
     */
    @Bean
    DirectExchange forecastExchange() {
        return ExchangeBuilder.directExchange(EXCHANGE).durable(true).build();
    }

    /**
     * Reddedilen mesajlar DEAD_LETTER_EXCHANGE'e gider.
     *
     * @return Tahmin kayıt kuyruğu
     */
    @Bean
    Queue forecastQueue() {
        return QueueBuilder.durable(QUEUE)
            .deadLetterExchange(DEAD_LETTER_EXCHANGE)
            .deadLetterRoutingKey(DEAD_LETTER_ROUTING_KEY)
            .build();
    }

    /**
     * @param forecastExchange Exchange
     * @param forecastQueue Kuyruk
     * @return Exchange → kuyruk bağı
     */
    @Bean
    Binding forecastBinding(DirectExchange forecastExchange, Queue forecastQueue) {
        return BindingBuilder.bind(forecastQueue).to(forecastExchange).with(ROUTING_KEY);
    }

    /**
     * @return Dead-letter exchange
     */
    @Bean
    DirectExchange forecastDeadLetterExchange() {
        return ExchangeBuilder.directExchange(DEAD_LETTER_EXCHANGE).durable(true).build();
    }

    /**
     * Mesajlar burada süresiz kalır; yönetim panelinden (15672) incelenip ana kuyruğa geri taşınabilir.
     *
     * @return DLQ
     */
    @Bean
    Queue forecastDeadLetterQueue() {
        return QueueBuilder.durable(DEAD_LETTER_QUEUE).build();
    }

    /**
     * @param forecastDeadLetterExchange Dead-letter exchange
     * @param forecastDeadLetterQueue DLQ
     * @return Dead-letter exchange → DLQ bağı
     */
    @Bean
    Binding forecastDeadLetterBinding(DirectExchange forecastDeadLetterExchange, Queue forecastDeadLetterQueue) {
        return BindingBuilder.bind(forecastDeadLetterQueue).to(forecastDeadLetterExchange).with(DEAD_LETTER_ROUTING_KEY);
    }
}