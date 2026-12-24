package com.matchforecast.backendv2.forecasts.absences;

import static org.assertj.core.api.Assertions.assertThat;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Map;
import java.util.Queue;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.zip.GZIPOutputStream;

import com.matchforecast.backendv2.forecasts.absences.PublishedScoreChecker.Response;
import com.matchforecast.backendv2.forecasts.absences.PublishedScores.Claim;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import tools.jackson.databind.json.JsonMapper;

/**
 * Haberlerdeki yapay zeka skorlarının okunması ve sayfada doğrulanması; örnekler v1'deki PublishedScoresTests ile aynı.
 */
class PublishedScoresTest {

    private static final URI ADDRESS = URI.create("https://www.haber.example/spor/derbi");
    private static final String TITLE = "Yapay zeka tahmin etti: Fenerbahçe - Trabzonspor";
    private static final MatchSummary MATCH = new MatchSummary(1, OffsetDateTime.parse("2026-12-13T20:00:00+03:00"), "Süper Lig", "Turkey", "Fenerbahçe", "Trabzonspor",
        "NS", null, null, null, null, null, 1, 2, null, null, null, null, null, 203, 2026, null);

    private static String page(String body, String title, String published) {
        return "<html><head><title>" + title + "</title><meta property=\"article:published_time\" content=\"" + published + "T10:00:00+03:00\">"
            + "<meta property=\"og:site_name\" content=\"Haber\"><script>var x = \"ChatGPT 9-0\";</script></head><body>" + body + "</body></html>";
    }

    private static String page(String body) {
        return page(body, TITLE, "2026-12-13");
    }

    private static AiScore verify(String html, String provider, int home, int away) {
        return PublishedScores.verify(html, ADDRESS, MATCH, new Claim(provider, home, away, ADDRESS.toString()));
    }

    @ParameterizedTest
    @CsvSource(delimiter = '|', value = {
        "<h2>CHATGPT: FENERBAHÇE 2-1 KAZANIR</h2>|GPT|2|1|true",
        "<p>ChatGPT: 2-2 biter</p><p>Grok: Fenerbahçe 2-1 kazanır veya 1-1 biter</p>|Grok|2|1|true",
        "<p>ChatGPT: 2-2 biter</p><p>Grok: Fenerbahçe 2-1 kazanır veya 1-1 biter</p>|Grok|1|1|false",
        "<p>ChatGPT: berabere der</p><p>Grok: Fenerbahçe 2-1 kazanır</p>|GPT|2|1|false",
        "<b>GEMİNİ'NİN TAHMİNİ:</b> Fenerbahçe 2 – 2 Trabzonspor|Gemini|2|2|true",
        "Claude: Trabzonspor 2-1 kazanır|Claude|1|2|true",
        "Claude: Trabzonspor 2-1 kazanır|Claude|2|1|false",
        "Claude: Trabzonspor 1-2 Fenerbahçe|Claude|2|1|true",
        "Claude, bordo-mavililerin 2-1 kazanacağını söylüyor. Claude: Fenerbahçe 1-2 Trabzonspor|Claude|1|2|true",
        "Claude, bordo-mavililerin 2-1 kazanacağını söylüyor. Claude: Fenerbahçe 1-2 Trabzonspor|Claude|2|1|false",
        "ChatGPT 4-2-3-1 dizilişini bekliyor|GPT|3|1|false",
        "Skor yazmayan haber|GPT|9|0|false"})
    void findsTheScoreNextToTheModelName(String body, String provider, int home, int away, boolean found) {
        assertThat(verify(page(body), provider, home, away)).isEqualTo(found ? new AiScore(provider, home, away, "Haber", ADDRESS.toString()) : null);
    }

    @ParameterizedTest
    @CsvSource({"Yapay zeka tahmin etti: Fenerbahçe - Beşiktaş,2026-12-13", TITLE + ",2026-05-02", TITLE + ",2026-12-14", TITLE + ",''"})
    void rejectsNewsOfAnotherMatch(String title, String published) {
        assertThat(verify(page("ChatGPT: Fenerbahçe 2-1", title, published), "GPT", 2, 1)).isNull();
    }

    @Test
    void usesTheHostWhenTheSiteNameIsMissing() {
        assertThat(verify(page("ChatGPT: 2-1").replace("og:site_name", "x"), "GPT", 2, 1).source()).isEqualTo("haber.example");
    }

    @Test
    void unknownModelsAndInvalidRowsAreDropped() {
        JsonMapper json = JsonMapper.builder().build();

        assertThat(PublishedScores.claims(json.readTree("""
            [ { "model": "ChatGPT", "home": 2, "away": "1", "url": "https://a.example" }, { "model": "DeepSeek", "home": 1, "away": 1, "url": "https://a.example" },
              { "model": "Grok", "home": 12, "away": 1, "url": "https://a.example" }, { "model": "Claude", "home": 1, "away": 1 }, "bozuk" ]
            """))).containsExactly(new Claim("GPT", 2, 1, "https://a.example"));
        assertThat(PublishedScores.claims(json.readTree("{}").path("aiScores"))).isEmpty();
    }

    @Test
    void checkerFollowsRedirectsAndFallsBackToSearchPages() {
        Queue<String> asked = new ConcurrentLinkedQueue<>();
        PublishedScoreChecker checker = new PublishedScoreChecker(address -> {
            asked.add(address.toString());

            return switch (address.toString()) {
                case "https://search.example/r1" -> new Response(302, Map.of("location", ADDRESS.toString()), null);
                case "https://search.example/r2" -> new Response(302, Map.of("location", "http://127.0.0.1:8080/"), null);
                case "https://www.haber.example/spor/derbi" -> new Response(200, Map.of(), page("ChatGPT: Fenerbahçe 2-1. Grok: 3-1"));
                default -> new Response(404, Map.of(), null);
            };
        });

        List<AiScore> scores = checker.verify(MATCH, List.of(new Claim("GPT", 2, 1, "https://uydurma.example/yok"), new Claim("Grok", 0, 0, "file:///etc/passwd")),
            List.of("https://search.example/r2", "https://search.example/r1"));

        assertThat(scores).containsExactly(new AiScore("GPT", 2, 1, "Haber", ADDRESS.toString()));
        assertThat(asked).noneMatch(a -> a.contains("127.0.0.1") || a.startsWith("file:"));
    }

    @Test
    void readsChunkedAndCompressedPages() throws IOException {
        ByteArrayOutputStream zipped = new ByteArrayOutputStream();
        try (GZIPOutputStream gzip = new GZIPOutputStream(zipped)) {
            gzip.write("<p>Fenerbahçe</p>".getBytes(StandardCharsets.UTF_8));
        }

        ByteArrayOutputStream http = new ByteArrayOutputStream();
        byte[] body = zipped.toByteArray();
        http.writeBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nTransfer-Encoding: chunked\r\nContent-Encoding: gzip\r\n\r\n5\r\n".getBytes(StandardCharsets.US_ASCII));
        http.write(body, 0, 5);
        http.writeBytes(("\r\n" + Integer.toHexString(body.length - 5) + "\r\n").getBytes(StandardCharsets.US_ASCII));
        http.write(body, 5, body.length - 5);
        http.writeBytes("\r\n0\r\n\r\n".getBytes(StandardCharsets.US_ASCII));

        assertThat(read(http.toByteArray()).body()).isEqualTo("<p>Fenerbahçe</p>");
        assertThat(read("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 2\r\n\r\nabcd".getBytes(StandardCharsets.US_ASCII)).body()).isEqualTo("ab");
        assertThat(read("HTTP/1.1 200 OK\r\nContent-Type: application/pdf\r\n\r\nabcd".getBytes(StandardCharsets.US_ASCII)).body()).isNull();
    }

    private static Response read(byte[] http) throws IOException {
        return PublishedScoreChecker.response(new ByteArrayInputStream(http), System.nanoTime() + 5_000_000_000L);
    }
}
