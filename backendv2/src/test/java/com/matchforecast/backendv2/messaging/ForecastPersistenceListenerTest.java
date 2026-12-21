package com.matchforecast.backendv2.messaging;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;

import java.math.BigDecimal;
import java.nio.charset.StandardCharsets;
import java.util.Map;

import com.matchforecast.backendv2.config.AiProperties;
import org.junit.jupiter.api.Test;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageProperties;
import org.springframework.amqp.rabbit.core.RabbitTemplate;
import tools.jackson.databind.json.JsonMapper;

/**
 * V1 ile ortak kuyruk: bozuk mesaj v1 biçimindeki başlıklarla DLQ'ya yazılır ve kayıt denenmez.
 */
class ForecastPersistenceListenerTest {

    private final ForecastPersistence persistence = mock(ForecastPersistence.class);
    private final RabbitTemplate rabbit = mock(RabbitTemplate.class);
    private final ForecastPersistenceListener listener = new ForecastPersistenceListener(persistence, JsonMapper.builder().build(), rabbit,
        "matchforecast.forecast.generated.dlq", new AiProperties(8000, 200, new AiProperties.Gemini("https://example", "key", "gemini-test", "low", BigDecimal.ZERO, BigDecimal.ZERO)));

    @Test
    void dlqHeadersKeepOriginalsAndReplaceErrorAndId() {
        Map<String, Object> headers = ForecastPersistenceListener.dlqHeaders(
            Map.of("event-type", "ForecastGenerated", "fixture-id", 77, "error", "old", "dlq-id", 1L), "JsonException: bad");

        assertThat(headers).containsEntry("event-type", "ForecastGenerated").containsEntry("fixture-id", 77).containsEntry("error", "JsonException: bad");
        assertThat((Long) headers.get("dlq-id")).isGreaterThan(System.currentTimeMillis() * 1000 - 1_000_000);
        assertThat(ForecastMessaging.nextDlqId()).isLessThan(ForecastMessaging.nextDlqId());
    }

    @Test
    void invalidMessageGoesToDlqWithoutPersisting() {
        MessageProperties properties = new MessageProperties();
        properties.setHeader("event-type", "ForecastGenerated");
        properties.setHeader("fixture-id", 77);

        listener.onMessage(new Message("not json".getBytes(StandardCharsets.UTF_8), properties));

        verify(rabbit).send(eq(""), eq("matchforecast.forecast.generated.dlq"), any(Message.class));
        verify(persistence, never()).saveForecast(any(), anyString(), anyString(), anyString(), any());
    }
}