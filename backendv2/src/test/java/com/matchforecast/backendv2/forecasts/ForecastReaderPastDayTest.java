package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.mock;

import java.time.OffsetDateTime;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;
import tools.jackson.databind.json.JsonMapper;

/**
 * Geçmiş günün listesi: maç bilgisi kayıttaki tahminden, skor ve durum maç sonucundan (v1'deki AnalyzedOnDayAsync).
 */
class ForecastReaderPastDayTest {

    private final ForecastReader reader = new ForecastReader(mock(StringRedisTemplate.class), mock(JdbcClient.class), JsonMapper.builder().build(),
        "MatchForecast:");

    @Test
    void savedMatchIsReadAndResultApplied() {
        String json = """
            {"match":{"id":77,"kickoff":"2026-12-20T16:00:00Z","league":"Süper Lig","country":"Turkey","homeTeam":"Galatasaray",
              "awayTeam":"Fenerbahçe","status":"NS","homeTeamId":645,"awayTeamId":611,"leagueId":203,"season":2026},"generatedAt":"2026-12-20T00:00:00Z"}
            """;

        MatchSummary match = reader.savedMatch(json);

        assertThat(match.id()).isEqualTo(77);
        assertThat(match.kickoff()).isEqualTo(OffsetDateTime.parse("2026-12-20T19:00:00+03:00"));
        assertThat(match.kickoff().getOffset().getTotalSeconds()).isEqualTo(3 * 3600);

        MatchSummary settled = ForecastReader.withResult(match, new ForecastReader.SettledResult(77, "FT", 2, 1, 1, 0));
        assertThat(settled.status()).isEqualTo("FT");
        assertThat(settled.homeGoals()).isEqualTo(2);
        assertThat(settled.halftimeAway()).isZero();
        assertThat(settled.homeTeam()).isEqualTo("Galatasaray");
        assertThat(reader.savedMatch("{\"generatedAt\":\"x\"}")).isNull();
        assertThat(reader.savedMatch("not json")).isNull();
    }
}