package com.matchforecast.backendv2.messaging;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.when;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.models.common.message.ForecastMatchInfo;
import com.matchforecast.backendv2.models.common.message.ForecastPayload;
import org.junit.jupiter.api.Test;
import org.springframework.jdbc.core.simple.JdbcClient;

/**
 * Maç başladıktan sonra üretilen tahmin maç öncesi kaydı ezmez; bu durumda yalnızca ikinci yarı analizi eklenir.
 */
class ForecastPersistenceTest {

    private static final OffsetDateTime KICKOFF = OffsetDateTime.parse("2026-12-22T20:30:00+03:00");

    private final List<String> statements = new ArrayList<>();

    @Test
    void secondHalfIsAddedOnlyWhenThePreMatchForecastIsKept() {
        save(0);
        assertThat(statements).hasSize(2);
        assertThat(statements.get(0)).contains("where not (saved.generated_at <= saved.kickoff and excluded.generated_at > excluded.kickoff)");
        assertThat(statements.get(1)).contains("'{secondHalf}'");

        statements.clear();
        save(1);
        assertThat(statements).hasSize(1);
    }

    private void save(int updatedRows) {
        JdbcClient jdbc = mock(JdbcClient.class);
        JdbcClient.StatementSpec statement = mock(JdbcClient.StatementSpec.class);
        when(statement.param(anyString(), any())).thenReturn(statement);
        when(statement.update()).thenReturn(updatedRows);
        when(jdbc.sql(anyString())).thenAnswer(call -> {
            statements.add(call.getArgument(0));

            return statement;
        });
        ForecastPayload payload = new ForecastPayload(new ForecastMatchInfo(1, KICKOFF, "Türkiye Kupası", "Turkey", "Fenerbahçe", "24 Erzincanspor"), KICKOFF.plusMinutes(7));

        new ForecastPersistence(jdbc).saveForecast(payload, "{}", "Gemini", "gemini-test", null);
    }
}
