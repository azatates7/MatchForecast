package com.matchforecast.backendv2.forecasts.absences;

import java.io.BufferedInputStream;
import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.URI;
import java.nio.charset.Charset;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.function.Function;
import java.util.function.Supplier;
import java.util.stream.Stream;
import java.util.zip.GZIPInputStream;

import com.matchforecast.backendv2.forecasts.absences.PublishedScores.Claim;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import jakarta.annotation.PreDestroy;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.stereotype.Component;

/**
 * Yapay zeka skorlarını yayımlandıkları haberde doğrular; v1'deki PublishedScoreChecker ile aynı kurallar. Skorun sayfada yazıp yazmadığına PublishedScores karar verir.
 * - SourceLinkChecker ile aynı SSRF koruması: yalnızca http / https ve varsayılan port, yerel / özel IP'ye bağlanılmaz. Yönlendirme elle izlenir (en çok MAX_REDIRECTS); her adım yeniden denetlenir.
 * - Sayfanın en çok MAX_BYTES'ı okunur, en çok MAX_PARALLEL sayfa aynı anda açılır; açılamayan sayfanın skoru gösterilmez.
 * - Her sayfa bir araştırmada bir kez açılır; sonuç araştırma raporuyla önbellekte kalır.
 */
@Component
public class PublishedScoreChecker {

    private static final int MAX_PAGES = 6;
    private static final int MAX_PARALLEL = 6;
    private static final int MAX_REDIRECTS = 3;
    private static final int MAX_BYTES = 2 * 1024 * 1024;
    private static final int MAX_LINE = 8192;
    private static final int MAX_HEADERS = 100;
    private static final Duration TIMEOUT = Duration.ofSeconds(6);
    private static final String USER_AGENT = "Mozilla/5.0 (compatible; MatchForecast/1.0; +https://matchforecast.online)";
    private static final Log LOG = LogFactory.getLog(PublishedScoreChecker.class);

    private final ExecutorService executor = Executors.newCachedThreadPool(runnable -> {
        Thread thread = new Thread(runnable, "published-scores");
        thread.setDaemon(true);

        return thread;
    });
    private final Function<URI, Response> http;

    /**
     * Sayfaları internetten açar.
     */
    @Autowired
    public PublishedScoreChecker() {
        this(PublishedScoreChecker::get);
    }

    /**
     * @param http Adresin cevabı (testte sahte)
     */
    PublishedScoreChecker(Function<URI, Response> http) {
        this.http = http;
    }

    /**
     * Bir adresin cevabı.
     *
     * @param status HTTP durumu
     * @param headers Başlıklar (küçük harfli adla)
     * @param body Gövde; yalnızca başarılı HTML ya da XML cevabında dolu
     */
    record Response(int status, Map<String, String> headers, String body) {
    }

    /**
     * Açılan sayfa.
     *
     * @param asked İstenen adres
     * @param address Yönlendirmelerden sonraki adres
     * @param html Sayfanın (en çok MAX_BYTES) içeriği; HTML ya da XML
     */
    record Page(String asked, URI address, String html) {
    }

    /**
     * Modelin yazdığı skorları haber sayfalarında arar.
     *
     * @param match Maç
     * @param claims Aranan skorlar
     * @param searchPages Google aramasının döndürdüğü sayfalar; skor modelin yazdığı adreste bulunamazsa bunlara bakılır
     * @return Sayfada bulunan skorlar, model başına en çok bir tane; hata fırlatmaz
     */
    public List<AiScore> verify(MatchSummary match, List<Claim> claims, List<String> searchPages) {
        Map<String, AiScore> scores = new HashMap<>();
        if (claims.isEmpty()) {
            return List.of();
        }

        try {
            List<String> written = claims.stream().map(Claim::url).distinct().limit(MAX_PAGES).toList();
            List<Page> pages = read(written);
            // Önce her skor kendi yazılan adresinde, sonra diğer sayfalarda aranır.
            for (Claim claim : claims) {
                add(scores, match, claim, Stream.concat(pages.stream().filter(p -> p.asked().equals(claim.url())), pages.stream()));
            }

            if (claims.stream().anyMatch(c -> !scores.containsKey(c.provider()))) {
                List<Page> others = read(searchPages.stream().filter(u -> !written.contains(u)).distinct().limit(MAX_PAGES).toList());
                claims.forEach(claim -> add(scores, match, claim, others.stream()));
            }
        } catch (RuntimeException ex) {
            LOG.warn("Published AI scores for fixture " + match.id() + " could not be verified; the rest are not shown.", ex);
        }

        LOG.info(scores.size() + " of " + claims.size() + " published AI scores verified for fixture " + match.id() + ".");

        return claims.stream().map(c -> scores.get(c.provider())).filter(Objects::nonNull).distinct().toList();
    }

    private static void add(Map<String, AiScore> scores, MatchSummary match, Claim claim, Stream<Page> pages) {
        if (!scores.containsKey(claim.provider())) {
            pages.map(p -> PublishedScores.verify(p.html(), p.address(), match, claim)).filter(Objects::nonNull).findFirst()
                .ifPresent(score -> scores.put(claim.provider(), score));
        }
    }

    /**
     * Sayfaları açar (haber, haber listesi, site haritası).
     *
     * @param urls Adresler
     * @return Açılabilen sayfalar; hata fırlatmaz
     */
    List<Page> read(List<String> urls) {
        List<Page> pages = new ArrayList<>();
        for (int i = 0; i < urls.size(); i += MAX_PARALLEL) {
            List<CompletableFuture<Page>> group = urls.subList(i, Math.min(urls.size(), i + MAX_PARALLEL)).stream()
                .map(url -> CompletableFuture.supplyAsync(() -> read(url), executor)).toList();
            group.stream().map(CompletableFuture::join).filter(Objects::nonNull).forEach(pages::add);
        }

        return pages;
    }

    /**
     * İsteği bekletmeden çalıştırır.
     *
     * @param <T> Sonuç
     * @param work İş
     * @return Sürmekte olan iş
     */
    <T> CompletableFuture<T> inBackground(Supplier<T> work) {
        return CompletableFuture.supplyAsync(work, executor);
    }

    private Page read(String url) {
        try {
            URI address = SourceLinkChecker.checkable(url);
            for (int i = 0; i <= MAX_REDIRECTS && address != null; i++) {
                Response response = http.apply(address);
                if (response == null) {
                    return null;
                }

                String location = response.headers().get("location");
                if (response.status() < 300 || response.status() >= 400 || location == null) {
                    return response.status() < 300 && response.body() != null ? new Page(url, address, response.body()) : null;
                }

                address = SourceLinkChecker.checkable(address.resolve(location).toString());
            }
        } catch (RuntimeException ex) {
            LOG.debug("News page " + url + " could not be read; its scores are not shown.", ex);
        }

        return null;
    }

    private static Response get(URI address) {
        try {
            return SourceLinkChecker.exchange(address, TIMEOUT, socket -> {
                SourceLinkChecker.send(socket, address, USER_AGENT, "text/html, application/xml, text/xml");

                return response(socket.getInputStream(), System.nanoTime() + TIMEOUT.toNanos());
            });
        } catch (IOException ex) {
            LOG.debug("News page " + address + " could not be opened; its scores are not shown.", ex);

            return null;
        }
    }

    /**
     * HTTP/1.1 cevabını okur (parçalı ve gzip gövde dahil).
     *
     * @param stream Bağlantının girişi
     * @param deadline Okumanın bitmesi gereken an (System.nanoTime)
     * @return Cevap
     * @throws IOException Cevap bozuksa ya da süre dolarsa
     */
    static Response response(InputStream stream, long deadline) throws IOException {
        InputStream input = new BufferedInputStream(stream);
        String[] status = line(input).split(" ");
        if (status.length < 2 || !status[0].startsWith("HTTP/") || !status[1].matches("[1-5][0-9]{2}")) {
            throw new IOException("Not an HTTP response.");
        }

        Map<String, String> headers = new HashMap<>();
        for (String line = line(input); !line.isEmpty(); line = line(input)) {
            int colon = line.indexOf(':');
            if (colon > 0) {
                headers.putIfAbsent(line.substring(0, colon).strip().toLowerCase(Locale.ROOT), line.substring(colon + 1).strip());
            }

            if (headers.size() > MAX_HEADERS) {
                throw new IOException("Too many headers.");
            }
        }

        int code = Integer.parseInt(status[1]);
        String type = headers.getOrDefault("content-type", "").toLowerCase(Locale.ROOT);
        if (code >= 300 || !(type.startsWith("text/html") || type.split(";")[0].strip().endsWith("xml"))) {
            return new Response(code, headers, null);
        }

        byte[] body = body(input, headers, deadline);
        // Eski Türkçe kodlamalarda da rakamlar ve model adları aynıdır; aksanlı harfi okunamayan takım eşleşmezse skor gösterilmez.
        Charset charset = type.contains("iso-8859") ? StandardCharsets.ISO_8859_1 : StandardCharsets.UTF_8;

        return new Response(code, headers, new String(body, charset));
    }

    private static byte[] body(InputStream input, Map<String, String> headers, long deadline) throws IOException {
        ByteArrayOutputStream body = new ByteArrayOutputStream();
        if (headers.getOrDefault("transfer-encoding", "").toLowerCase(Locale.ROOT).contains("chunked")) {
            for (int size = chunk(line(input)); size > 0 && body.size() < MAX_BYTES; size = chunk(line(input))) {
                copy(input, body, size, deadline);
                line(input);
            }
        } else {
            String length = headers.getOrDefault("content-length", "");
            copy(input, body, length.matches("\\d{1,9}") ? Integer.parseInt(length) : MAX_BYTES, deadline);
        }

        if (!headers.getOrDefault("content-encoding", "").toLowerCase(Locale.ROOT).contains("gzip")) {
            return body.toByteArray();
        }

        try (InputStream unzipped = new GZIPInputStream(new ByteArrayInputStream(body.toByteArray()))) {
            return unzipped.readNBytes(MAX_BYTES);
        }
    }

    // En çok length bayt, toplamda MAX_BYTES'ı geçmeden.
    private static void copy(InputStream input, ByteArrayOutputStream body, int length, long deadline) throws IOException {
        byte[] buffer = new byte[8192];
        int left = Math.min(length, MAX_BYTES - body.size());
        while (left > 0) {
            int read = input.read(buffer, 0, Math.min(buffer.length, left));
            if (read < 0) {
                return;
            } else if (System.nanoTime() > deadline) {
                throw new IOException("Page took too long.");
            }

            body.write(buffer, 0, read);
            left -= read;
        }
    }

    private static int chunk(String line) throws IOException {
        String size = line.split(";")[0].strip();
        if (!size.matches("[0-9a-fA-F]{1,7}")) {
            throw new IOException("Invalid chunk size.");
        }

        return Integer.parseInt(size, 16);
    }

    private static String line(InputStream input) throws IOException {
        StringBuilder line = new StringBuilder();
        for (int c = input.read(); c != '\n'; c = input.read()) {
            if (c < 0 || line.length() > MAX_LINE) {
                throw new IOException("Incomplete HTTP response.");
            }

            line.append((char) c);
        }

        return line.toString().strip();
    }

    @PreDestroy
    void shutdown() {
        executor.shutdownNow();
    }
}
