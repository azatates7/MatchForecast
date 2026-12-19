package com.matchforecast.backendv2.forecasts.engine;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import org.junit.jupiter.api.Test;

/**
 * Model cevabının okunması: kod bloğu / ön metin, büyük-küçük harf ve metin sayılar.
 */
class AiResponseParserTest {

    @Test
    void readsJsonInsideCodeBlock() {
        String raw = """
            İşte analiz:
            ```json
            {"summary":"Dengeli.","summaryEn":"Balanced.","HomeGoals":{"expected":"1.4","reasoning":"a","reasoningEn":"b"},
             "awayGoals":{"expected":1.1,"reasoning":"c"},"corners":null,"extra":1}
            ```""";

        AiStatsResponse response = AiResponseParser.parse(raw);

        assertThat(response.summary()).isEqualTo("Dengeli.");
        assertThat(response.homeGoals().expected()).isEqualTo(1.4);
        assertThat(response.awayGoals().reasoningEn()).isNull();
        assertThat(response.corners()).isNull();
        assertThat(response.penalties()).isNull();
    }

    @Test
    void rejectsTextWithoutJsonOrBrokenJson() {
        assertThatThrownBy(() -> AiResponseParser.parse("Üzgünüm, yapamam.")).isInstanceOf(ForecastException.class)
            .hasMessage("Yapay zeka cevabı JSON içermiyor.");
        assertThatThrownBy(() -> AiResponseParser.parse("{\"homeGoals\": {\"expected\": }")).isInstanceOf(ForecastException.class)
            .hasMessage("Yapay zeka cevabı okunamadı, tekrar deneyin.");
    }
}