package com.matchforecast.backendv2.messaging;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import java.time.OffsetDateTime;
import java.util.Map;
import java.util.UUID;

import com.matchforecast.backendv2.messaging.ForecastMessages.InvalidMessageException;
import com.matchforecast.backendv2.models.common.message.ForecastPayload;
import com.matchforecast.backendv2.models.common.message.ForecastRequestInfo;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Mesaj gövdesi ve başlıklarının v1 biçimiyle okunmasını sınar; RabbitMQ veya DB gerekmez.
 */
class ForecastMessagesTest {

    private static final OffsetDateTime NOW = OffsetDateTime.parse("2026-12-18T20:00:00+03:00");
    private final JsonMapper json = JsonMapper.builder().build();

    @Test
    void readsMatchFromV1ForecastResultJson() {
        // V1'in ForecastResult JSON'undan kısaltılmış örnek; fazladan alanlar yok sayılır.
        String body = """
            {"match":{"id":1234,"kickoff":"2026-12-19T19:00:00+03:00","league":"Süper Lig","country":"Turkey",
             "homeTeam":"Galatasaray","awayTeam":"Fenerbahçe","status":"NS","referee":null},
             "summary":{"tr":"...","en":"..."},"stats":[],"predictions":[],"generatedAt":"2026-12-18T10:15:30.1234567+03:00"}
            """;

        ForecastPayload payload = ForecastMessages.readForecast(body, json);

        assertThat(payload.match().id()).isEqualTo(1234);
        assertThat(payload.match().homeTeam()).isEqualTo("Galatasaray");
        assertThat(payload.generatedAt().toInstant()).isEqualTo(OffsetDateTime.parse("2026-12-18T07:15:30.1234567Z").toInstant());
    }

    @Test
    void messageWithoutMatchIsInvalid() {
        assertThatThrownBy(() -> ForecastMessages.readForecast("{}", json)).isInstanceOf(InvalidMessageException.class);
        assertThatThrownBy(() -> ForecastMessages.readForecast("not json", json)).isInstanceOf(InvalidMessageException.class);
    }

    @Test
    void readsRequestHeadersLikeV1() {
        UUID id = UUID.randomUUID();
        ForecastRequestInfo request = ForecastMessages.readRequest(Map.of(
            "request-id", id.toString(),
            "initiated-by", "scheduler",
            "requested-at", "2026-12-18T03:00:00.0000000+03:00",
            "request-kind", "SecondHalf"), NOW);

        assertThat(request).isEqualTo(new ForecastRequestInfo(id, "scheduler", OffsetDateTime.parse("2026-12-18T03:00:00+03:00"), "SecondHalf"));
    }

    @Test
    void missingOptionalHeadersFallBackLikeV1() {
        UUID id = UUID.randomUUID();
        ForecastRequestInfo request = ForecastMessages.readRequest(Map.of("request-id", id.toString(), "request-kind", "Unknown"), NOW);

        assertThat(request).isEqualTo(new ForecastRequestInfo(id, "system", NOW, "Generated"));
        assertThat(ForecastMessages.readRequest(Map.of(), NOW)).isNull();
        assertThat(ForecastMessages.readRequest(Map.of("request-id", "not-a-guid"), NOW)).isNull();
    }
}