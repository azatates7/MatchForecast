package com.matchforecast.backendv2.ai;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;

import java.io.IOException;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.concurrent.CopyOnWriteArrayList;

import com.matchforecast.backendv2.config.AiProperties;
import com.sun.net.httpserver.HttpServer;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;

/**
 * Google aramalı çağrının HTTP isteği (yerel sahte sunucuya karşı).
 */
class GeminiSearchTest {

    private final JsonMapper json = JsonMapper.builder().build();
    private final List<String> requests = new CopyOnWriteArrayList<>();
    private HttpServer server;
    private int status = 200;

    @BeforeEach
    void start() throws IOException {
        server = HttpServer.create(new InetSocketAddress(InetAddress.getLoopbackAddress(), 0), 0);
        server.createContext("/", exchange -> {
            requests.add(exchange.getRequestURI() + "\n" + new String(exchange.getRequestBody().readAllBytes(), StandardCharsets.UTF_8));
            byte[] body = "{\"candidates\":[]}".getBytes(StandardCharsets.UTF_8);
            exchange.sendResponseHeaders(status, body.length);
            exchange.getResponseBody().write(body);
            exchange.close();
        });
        server.start();
    }

    @AfterEach
    void stop() {
        server.stop(0);
    }

    private JsonNode search() {
        String url = "http://" + server.getAddress().getAddress().getHostAddress() + ":" + server.getAddress().getPort() + "/v1beta/";

        return new GeminiClient(new AiProperties(8000, 0, new AiProperties.Gemini(url, "test", "gemini-forecast", "high", null, null)), json)
            .search("gemini-search", "low", "sistem", "kullanıcı");
    }

    @Test
    void sendsTheSearchToolWithItsOwnModelAndThinkingLevel() {
        assertThat(search().has("candidates")).isTrue();

        assertThat(requests).singleElement().satisfies(request -> {
            assertThat(request).startsWith("/v1beta/models/gemini-search:generateContent");
            assertThat(request).contains("\"tools\":[{\"google_search\":{}}]", "\"thinkingLevel\":\"low\"", "\"maxOutputTokens\":8000");
        });
    }

    @Test
    void paidSearchIsNotRetried() {
        status = 503;

        assertThatThrownBy(this::search).isInstanceOfSatisfying(AiException.class, ex -> assertThat(ex.getUpstreamStatus()).isEqualTo(503));
        assertThat(requests).hasSize(1);
    }
}
