package com.matchforecast.backendv2.ai;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import java.math.BigDecimal;
import java.util.Map;

import com.matchforecast.backendv2.config.AiProperties;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Gemini isteğinin v1 ile aynı kurulduğunu ve cevabın aynı şekilde okunduğunu sınar; ağ isteği yapılmaz.
 */
class GeminiClientTest {

    private static final AiProperties PROPERTIES = new AiProperties(8000, 200, new AiProperties.Gemini(
        "https://generativelanguage.googleapis.com/v1beta/", "key", "gemini-3.1-flash-lite", " LOW ",
        new BigDecimal("0.25"), new BigDecimal("1.5")));

    private final JsonMapper json = JsonMapper.builder().build();
    private final GeminiClient client = new GeminiClient(PROPERTIES, json);

    @Test
    @SuppressWarnings("unchecked")
    void requestBodyHasSystemInstructionAndThinkingLevel() {
        Map<String, Object> body = client.requestBody("sistem", "kullanıcı");
        Map<String, Object> config = (Map<String, Object>) body.get("generationConfig");

        assertThat(config).containsEntry("maxOutputTokens", 8000);
        assertThat(config.get("thinkingConfig")).isEqualTo(Map.of("thinkingLevel", "low"));
        assertThat(json.writeValueAsString(body)).contains("\"systemInstruction\":{\"parts\":[{\"text\":\"sistem\"}]}");
    }

    @Test
    void parseSkipsThoughtPartsAndCountsThinkingAsOutput() {
        String response = """
            {"candidates":[{"content":{"parts":[{"text":"düşünüyorum...","thought":true},{"text":"{\\"a\\":"},{"text":"1}"}]},
              "finishReason":"STOP"}],
             "usageMetadata":{"promptTokenCount":1200,"candidatesTokenCount":300,"thoughtsTokenCount":150}}
            """;

        AiCompletion completion = client.parse(response);

        assertThat(completion.text()).isEqualTo("{\"a\":1}");
        assertThat(completion.inputTokens()).isEqualTo(1200);
        assertThat(completion.outputTokens()).isEqualTo(450);
    }

    @Test
    void emptyAnswerAtTokenLimitAsksToRaiseMaxTokens() {
        String response = "{\"candidates\":[{\"content\":{\"parts\":[]},\"finishReason\":\"MAX_TOKENS\"}]}";

        assertThatThrownBy(() -> client.parse(response)).isInstanceOf(AiException.class).hasMessageContaining("Ai:MaxTokens");
    }

    @Test
    void upstreamQuotaBecomes503AndKeepsRealStatus() {
        AiException quota = AiException.upstream("Gemini", 429);
        AiException key = AiException.upstream("Gemini", 403);

        assertThat(quota.getStatus().value()).isEqualTo(503);
        assertThat(quota.getUpstreamStatus()).isEqualTo(429);
        assertThat(key.getStatus().value()).isEqualTo(502);
    }
}