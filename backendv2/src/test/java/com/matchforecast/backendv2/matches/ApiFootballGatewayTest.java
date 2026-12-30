package com.matchforecast.backendv2.matches;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.mockito.Mockito.mock;

import java.io.IOException;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.Map;
import java.util.concurrent.CopyOnWriteArrayList;

import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.sun.net.httpserver.HttpServer;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.data.redis.core.StringRedisTemplate;
import tools.jackson.databind.json.JsonMapper;

// Futbol verisinin v1 üzerinden okunması ve v1 yokken doğrudan API-Football'a düşme.
class ApiFootballGatewayTest {

    private static final String EMPTY = "{\"errors\":[],\"response\":[]}";

    private final List<String> requests = new CopyOnWriteArrayList<>();
    private HttpServer server;
    private String url;
    private int gatewayStatus = 200;
    private String gatewayBody = EMPTY;

    @BeforeEach
    void start() throws IOException {
        server = HttpServer.create(new InetSocketAddress("127.0.0.1", 0), 0);
        server.createContext("/", exchange -> {
            String path = exchange.getRequestURI().toString();
            requests.add(path + " " + exchange.getRequestHeaders().getFirst("x-apisports-key"));
            boolean gateway = path.startsWith("/internal/");
            byte[] body = (gateway ? gatewayBody : EMPTY).getBytes(StandardCharsets.UTF_8);
            exchange.getResponseHeaders().add("Content-Type", "application/json");
            exchange.sendResponseHeaders(gateway ? gatewayStatus : 200, body.length);
            exchange.getResponseBody().write(body);
            exchange.close();
        });
        server.start();
        url = "http://127.0.0.1:" + server.getAddress().getPort();
    }

    @AfterEach
    void stop() {
        server.stop(0);
    }

    private ApiFootballClient client(String gatewayUrl) {
        return new ApiFootballClient(new ApiFootballProperties(url + "/direct/", "key", "Europe/Istanbul", gatewayUrl, 30), JsonMapper.builder().build(),
            mock(StringRedisTemplate.class), "MatchForecast:", mock(ApiFootballRequestLog.class), mock(ApiFootballQuotaAlert.class));
    }

    @Test
    void gatewayIsUsedWithSharedKey() {
        client(url + "/internal/football").lineups(7);

        assertEquals(List.of("/internal/football/fixtures/lineups?fixture=7 key"), requests);
    }

    @Test
    void withoutGatewayApiFootballIsUsed() {
        client("").lineups(7);

        assertEquals(List.of("/direct/fixtures/lineups?fixture=7 key"), requests);
    }

    @Test
    void missingGatewayFallsBack() {
        gatewayStatus = 404;
        client(url + "/internal/football/").lineups(7);
        assertEquals(2, requests.size());
        assertTrue(requests.get(1).startsWith("/direct/"));

        requests.clear();
        client("http://127.0.0.1:1/internal/football").lineups(7);
        assertEquals(List.of("/direct/fixtures/lineups?fixture=7 key"), requests);
    }

    @Test
    void sourceErrorIsNotRetried() {
        gatewayBody = "{\"errors\":{\"bzzoiro\":\"HTTP 500\"},\"response\":[]}";

        assertThrows(ApiFootballException.class, () -> client(url + "/internal/football").lineups(7));
        assertEquals(1, requests.size());
        assertTrue(ApiFootballClient.errorOf(Map.of("bzzoiro", "x")).getMessage().contains("Futbol verisi")
            || ApiFootballClient.errorOf(Map.of("bzzoiro", "x")).getMessage().contains("football data"));
    }

    @Test
    void playerPhotoFollowsSource() {
        assertNull(FootballMedia.playerPhoto(null));
        assertEquals("https://media.api-sports.io/football/players/501.png", FootballMedia.playerPhoto(501));
        assertEquals("https://sports.bzzoiro.com/img/player/71/", FootballMedia.playerPhoto(1_000_000_071));
    }
}
