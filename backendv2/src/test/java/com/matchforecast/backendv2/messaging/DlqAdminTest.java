package com.matchforecast.backendv2.messaging;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyBoolean;
import static org.mockito.ArgumentMatchers.anyLong;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.nio.charset.StandardCharsets;
import java.time.OffsetDateTime;
import java.util.Date;
import java.util.HashMap;
import java.util.Map;

import com.matchforecast.backendv2.messaging.DlqAdmin.DlqException;
import com.matchforecast.backendv2.models.response.admin.DlqMessage;
import com.matchforecast.backendv2.models.response.admin.DlqReportResponse;
import com.rabbitmq.client.AMQP;
import com.rabbitmq.client.Channel;
import com.rabbitmq.client.Envelope;
import com.rabbitmq.client.GetResponse;
import com.rabbitmq.client.impl.LongStringHelper;
import org.junit.jupiter.api.Test;
import org.springframework.amqp.rabbit.core.ChannelCallback;
import org.springframework.amqp.rabbit.core.RabbitTemplate;
import org.springframework.http.HttpStatus;
import tools.jackson.databind.json.JsonMapper;

/**
 * RabbitMQ DLQ okuma ve silme (v1'deki RabbitMqDlqService ile aynı kurallar).
 */
class DlqAdminTest {

    private static final String DLQ = "matchforecast.forecast.generated.dlq";
    private static final String FORECAST = """
        {"match":{"id":77,"kickoff":"2026-12-20T19:00:00+03:00","homeTeam":"Galatasaray","awayTeam":"Fenerbahçe"},"generatedAt":"x"}
        """;

    private final RabbitTemplate rabbit = mock(RabbitTemplate.class);
    private final Channel channel = mock(Channel.class);
    private final DlqAdmin dlq = new DlqAdmin(rabbit, JsonMapper.builder().build(), true, "matchforecast.forecast.generated", DLQ);

    private static GetResponse message(long tag, long dlqId, String body) {
        Map<String, Object> headers = new HashMap<>();
        // RabbitMQ metin başlıklarını LongString olarak verir.
        headers.put("dlq-id", LongStringHelper.asLongString(String.valueOf(dlqId)));
        headers.put("fixture-id", 77);
        headers.put("error", LongStringHelper.asLongString("InvalidMessageException: bozuk"));
        AMQP.BasicProperties props = new AMQP.BasicProperties.Builder().headers(headers).timestamp(new Date(1_766_250_000_000L)).build();

        return new GetResponse(new Envelope(tag, false, "", DLQ), props, body.getBytes(StandardCharsets.UTF_8), 0);
    }

    @SuppressWarnings("unchecked")
    private void useChannel() throws Exception {
        when(rabbit.execute(any(ChannelCallback.class))).thenAnswer(inv -> ((ChannelCallback<Object>) inv.getArgument(0)).doInRabbit(channel));
    }

    @Test
    void reportReadsWithoutRemovingAnyMessage() throws Exception {
        useChannel();
        when(channel.messageCount(DLQ)).thenReturn(2L);
        when(channel.basicGet(DLQ, false)).thenReturn(message(1, 1001, FORECAST), message(2, 1002, "not json"));

        DlqReportResponse report = dlq.report();

        assertThat(report.enabled()).isTrue();
        assertThat(report.total()).isEqualTo(2);
        assertThat(report.broker()).isEqualTo("RabbitMQ");
        assertThat(report.messages()).extracting(DlqMessage::offset).containsExactlyInAnyOrder(1001L, 1002L);
        verify(channel).basicNack(1, false, true);
        verify(channel).basicNack(2, false, true);
        verify(channel, never()).basicAck(anyLong(), anyBoolean());
    }

    @Test
    void dismissRemovesOnlyTheMatchingMessage() throws Exception {
        useChannel();
        when(channel.messageCount(DLQ)).thenReturn(3L);
        when(channel.basicGet(DLQ, false)).thenReturn(message(1, 1001, FORECAST), message(2, 1002, FORECAST), message(3, 1003, FORECAST));

        dlq.dismiss(1002);

        verify(channel).basicAck(2, false);
        verify(channel).basicNack(1, false, true);
        verify(channel, never()).basicAck(eq(1L), anyBoolean());
        assertThatThrownBy(() -> dlq.dismiss(9999)).isInstanceOf(DlqException.class)
            .satisfies(ex -> assertThat(((DlqException) ex).status()).isEqualTo(HttpStatus.NOT_FOUND));
    }

    @Test
    void entryDescribesForecastOrShowsBodyPreview() {
        GetResponse forecast = message(1, 1001, FORECAST);
        DlqMessage entry = dlq.entry(FORECAST, forecast.getProps().getHeaders(), forecast.getProps().getTimestamp());

        assertThat(entry.match()).isEqualTo("Galatasaray – Fenerbahçe");
        assertThat(entry.kickoff()).isEqualTo(OffsetDateTime.parse("2026-12-20T19:00:00+03:00"));
        assertThat(entry.fixtureId()).isEqualTo(77);
        assertThat(entry.error()).isEqualTo("InvalidMessageException: bozuk");
        assertThat(entry.preview()).isNull();
        assertThat(entry.timestamp().getOffset().getTotalSeconds()).isEqualTo(3 * 3600);

        DlqMessage broken = dlq.entry("x".repeat(400), Map.of(), null);
        assertThat(broken.match()).isNull();
        assertThat(broken.preview()).hasSize(301).endsWith("…");
        assertThat(broken.offset()).isZero();
        assertThat(broken.timestamp().getYear()).isEqualTo(1);
    }

    @Test
    void disabledQueueReportsOffAndRefusesChanges() {
        DlqAdmin off = new DlqAdmin(rabbit, JsonMapper.builder().build(), false, "q", DLQ);

        assertThat(off.report().enabled()).isFalse();
        assertThatThrownBy(() -> off.replay(1)).isInstanceOf(DlqException.class)
            .satisfies(ex -> assertThat(((DlqException) ex).status()).isEqualTo(HttpStatus.CONFLICT));
    }
}