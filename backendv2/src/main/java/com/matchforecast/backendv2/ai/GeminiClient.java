package com.matchforecast.backendv2.ai;

import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.stream.Collectors;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.http.HttpStatus;
import org.springframework.http.MediaType;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.RestClient;
import org.springframework.web.client.RestClientException;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;

/**
 * Google Gemini API (generateContent) istemcisi; v1'deki GeminiForecastClient ile aynı istek, aynı cevap okuma ve aynı tekrar deneme.
 * Yalnızca geçici sunucu hatalarında (500 / 503 / 504) 2 ve 5 sn bekleyip tekrar dener; 429 tekrar denenmez (kota dolu).
 */
@Component
public class GeminiClient {

    public static final String PROVIDER = "Gemini";

    private static final Duration[] RETRY_DELAYS = {Duration.ofSeconds(2), Duration.ofSeconds(5)};
    private static final Log LOG = LogFactory.getLog(GeminiClient.class);

    private final RestClient rest;
    private final JsonMapper json;
    private final AiProperties properties;

    /**
     * @param properties AI ayarları
     * @param json JSON eşleyici
     */
    public GeminiClient(AiProperties properties, JsonMapper json) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(10));
        requestFactory.setReadTimeout(Duration.ofSeconds(90));

        String baseUrl = properties.gemini().baseUrl();
        this.rest = RestClient.builder()
            .baseUrl(baseUrl.endsWith("/") ? baseUrl.substring(0, baseUrl.length() - 1) : baseUrl)
            .requestFactory(requestFactory)
            .defaultHeader("x-goog-api-key", properties.gemini().apiKey())
            .build();
        this.json = json;
        this.properties = properties;
    }

    /**
     * Sistem ve kullanıcı istemini gönderir; modelin düz metin cevabını ve token kullanımını döner.
     *
     * @param systemPrompt Sistem istemi
     * @param userPrompt Kullanıcı istemi
     * @return Cevap
     */
    public AiCompletion complete(String systemPrompt, String userPrompt) {
        return complete(systemPrompt, userPrompt, properties.gemini().thinkingLevel());
    }

    /**
     * Bu çağrıya özel düşünme seviyesiyle gönderir.
     *
     * @param systemPrompt Sistem istemi
     * @param userPrompt Kullanıcı istemi
     * @param thinkingLevel Düşünme seviyesi (minimal / low / medium / high); boşsa modelin varsayılanı
     * @return Cevap
     */
    public AiCompletion complete(String systemPrompt, String userPrompt, String thinkingLevel) {
        AiProperties.Gemini gemini = properties.gemini();
        if (gemini.apiKey() == null || gemini.apiKey().isBlank()) {
            LOG.error("Ai:Gemini:ApiKey configuration is missing or empty.");

            throw new AiException(HttpStatus.INTERNAL_SERVER_ERROR,
                Lang.t("Ai:Gemini:ApiKey tanımlı değil.", "Ai:Gemini:ApiKey is not set."), null);
        }

        Raw raw = postWithRetry("/models/" + gemini.model() + ":generateContent", requestBody(systemPrompt, userPrompt, thinkingLevel));
        if (raw.status() < 200 || raw.status() >= 300) {
            LOG.error("Gemini API call failed with status code " + raw.status() + ". Raw response: " + raw.body());

            throw AiException.upstream(PROVIDER, raw.status());
        }

        return parse(raw.body());
    }

    /**
     * Google araması açık (tools: google_search) tek çağrı; tekrar denenmez (arama ücretlidir).
     *
     * @param model Model adı
     * @param thinkingLevel Düşünme seviyesi; boşsa modelin varsayılanı
     * @param systemPrompt Sistem istemi
     * @param userPrompt Kullanıcı istemi
     * @return Cevabın kök JSON'u (kaynaklar ve sorgular groundingMetadata'da)
     * @throws AiException Gemini'ye ulaşılamazsa, başarısız durum ya da okunamayan JSON dönerse
     */
    public JsonNode search(String model, String thinkingLevel, String systemPrompt, String userPrompt) {
        Map<String, Object> body = requestBody(systemPrompt, userPrompt, thinkingLevel);
        body.put("tools", List.of(Map.of("google_search", Map.of())));
        Raw raw = post("/models/" + model + ":generateContent", body);
        if (raw.status() < 200 || raw.status() >= 300) {
            LOG.warn("Gemini search returned HTTP " + raw.status() + ": " + raw.body().substring(0, Math.min(300, raw.body().length())));

            throw AiException.upstream(PROVIDER, raw.status());
        }

        try {
            return json.readTree(raw.body());
        } catch (JacksonException ex) {
            throw new AiException(HttpStatus.BAD_GATEWAY,
                Lang.t("AI servisi okunamayan bir yanıt döndü.", "The AI service returned an unreadable response."), null);
        }
    }

    /**
     * İstek gövdesi: systemInstruction, contents ve generationConfig (maxOutputTokens + isteğe bağlı thinkingConfig).
     *
     * @param systemPrompt Sistem istemi
     * @param userPrompt Kullanıcı istemi
     * @return Gövde
     */
    Map<String, Object> requestBody(String systemPrompt, String userPrompt) {
        return requestBody(systemPrompt, userPrompt, properties.gemini().thinkingLevel());
    }

    private Map<String, Object> requestBody(String systemPrompt, String userPrompt, String thinkingLevel) {
        Map<String, Object> generationConfig = new LinkedHashMap<>();
        generationConfig.put("maxOutputTokens", properties.maxTokens());
        if (thinkingLevel != null && !thinkingLevel.isBlank()) {
            generationConfig.put("thinkingConfig", Map.of("thinkingLevel", thinkingLevel.trim().toLowerCase(Locale.ROOT)));
        }

        Map<String, Object> body = new LinkedHashMap<>();
        body.put("systemInstruction", Map.of("parts", List.of(Map.of("text", systemPrompt))));
        body.put("contents", List.of(Map.of("role", "user", "parts", List.of(Map.of("text", userPrompt)))));
        body.put("generationConfig", generationConfig);

        return body;
    }

    /**
     * Cevabı okur: ilk adayın düşünme (thought) olmayan metin parçaları birleştirilir.
     * Düşünme token'ları çıktı olarak faturalandığı için çıktı token'ına eklenir.
     *
     * @param body Ham cevap
     * @return Cevap
     */
    AiCompletion parse(String body) {
        Response response;
        try {
            response = json.readValue(body, Response.class);
        } catch (JacksonException ex) {
            LOG.error("Gemini API returned unreadable JSON. Raw response: " + body);

            throw new AiException(HttpStatus.BAD_GATEWAY,
                Lang.t("AI servisi okunamayan bir yanıt döndü.", "The AI service returned an unreadable response."), null);
        }

        if (response.candidates() == null || response.candidates().isEmpty()) {
            LOG.error("Gemini API returned no candidates. Raw response: " + body);

            throw new AiException(HttpStatus.BAD_GATEWAY, Lang.t(
                "AI servisi yanıt üretmedi (içerik filtresi veya boş yanıt).",
                "The AI service produced no answer (content filter or empty response)."), null);
        }

        Candidate candidate = response.candidates().get(0);
        String text = candidate.content() == null || candidate.content().parts() == null ? "" : candidate.content().parts().stream()
            .filter(part -> part.text() != null && !Boolean.TRUE.equals(part.thought()))
            .map(Part::text)
            .collect(Collectors.joining());

        if (text.isBlank()) {
            String reason = candidate.finishReason() == null ? "UNKNOWN" : candidate.finishReason();
            LOG.error("Gemini API returned empty text. FinishReason: " + reason + ". Raw response: " + body);

            throw new AiException(HttpStatus.BAD_GATEWAY, "MAX_TOKENS".equals(reason)
                ? Lang.t("AI yanıtı token limitine takıldı. Ai:MaxTokens değerini artırın.", "The AI response hit the token limit. Increase Ai:MaxTokens.")
                : Lang.t("AI servisi boş yanıt döndü (finishReason: " + reason + ").", "The AI service returned an empty response (finishReason: " + reason + ")."),
                null);
        }

        Usage usage = response.usageMetadata();
        Integer outputTokens = null;
        if (usage != null && (usage.candidatesTokenCount() != null || usage.thoughtsTokenCount() != null)) {
            outputTokens = (usage.candidatesTokenCount() == null ? 0 : usage.candidatesTokenCount())
                + (usage.thoughtsTokenCount() == null ? 0 : usage.thoughtsTokenCount());
        }

        return new AiCompletion(text, usage == null ? null : usage.promptTokenCount(), outputTokens);
    }

    /**
     * POST; geçici sunucu hatalarında tekrar dener.
     *
     * @param path Yol
     * @param body Gövde
     * @return Durum ve ham cevap
     */
    private Raw postWithRetry(String path, Map<String, Object> body) {
        for (int attempt = 0; ; attempt++) {
            Raw raw = post(path, body);
            boolean transientError = raw.status() == 500 || raw.status() == 503 || raw.status() == 504;
            if (!transientError || attempt == RETRY_DELAYS.length) {
                return raw;
            }

            LOG.warn("Gemini API returned " + raw.status() + ", retrying in " + RETRY_DELAYS[attempt].toSeconds() + "s (attempt " + (attempt + 1) + ")");
            sleep(RETRY_DELAYS[attempt]);
        }
    }

    private Raw post(String path, Map<String, Object> body) {
        try {
            // Gövde burada JSON'a çevrilir; RestClient'ın kendi dönüştürücü seçimine bağlı kalınmaz.
            return rest.post().uri(path).contentType(MediaType.APPLICATION_JSON).body(json.writeValueAsString(body))
                .exchange((request, response) -> new Raw(response.getStatusCode().value(),
                    new String(response.getBody().readAllBytes(), StandardCharsets.UTF_8)));
        } catch (RestClientException ex) {
            LOG.error("Gemini API could not be reached.", ex);

            throw new AiException(HttpStatus.SERVICE_UNAVAILABLE, Lang.t(
                "AI servisine ulaşılamadı. Birkaç dakika sonra tekrar deneyin.",
                "The AI service could not be reached. Please try again in a few minutes."), null);
        }
    }

    /**
     * @param delay Bekleme
     */
    private static void sleep(Duration delay) {
        try {
            Thread.sleep(delay.toMillis());
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();

            throw new AiException(HttpStatus.SERVICE_UNAVAILABLE, Lang.t("AI isteği iptal edildi.", "The AI request was cancelled."), null);
        }
    }

    /**
     * @param status HTTP durumu
     * @param body Ham cevap
     */
    private record Raw(int status, String body) {
    }

    /**
     * @param candidates Adaylar
     * @param usageMetadata Token kullanımı
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Response(List<Candidate> candidates, Usage usageMetadata) {
    }

    /**
     * @param content İçerik
     * @param finishReason Bitiş nedeni (STOP, MAX_TOKENS, SAFETY...)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Candidate(Content content, String finishReason) {
    }

    /**
     * @param parts Parçalar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Content(List<Part> parts) {
    }

    /**
     * @param text Metin
     * @param thought Düşünme parçası mı
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Part(String text, Boolean thought) {
    }

    /**
     * @param promptTokenCount Girdi token'ı
     * @param candidatesTokenCount Cevap token'ı
     * @param thoughtsTokenCount Düşünme token'ı
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Usage(Integer promptTokenCount, Integer candidatesTokenCount, Integer thoughtsTokenCount) {
    }
}