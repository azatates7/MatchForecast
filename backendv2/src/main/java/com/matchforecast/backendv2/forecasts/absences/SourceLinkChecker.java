package com.matchforecast.backendv2.forecasts.absences;

import java.io.IOException;
import java.net.IDN;
import java.net.Inet4Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;

import com.matchforecast.backendv2.models.common.forecast.AbsenceSource;
import jakarta.annotation.PreDestroy;
import javax.net.ssl.SSLParameters;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Component;

/**
 * Modelin cevabına yazdığı kaynak adreslerini gösterilmeden önce açarak denetler; v1'deki SourceLinkChecker ile aynı kurallar (model adres uydurabilir).
 * - Yalnızca http / https ve varsayılan port; 404 / 410 ve bağlantı hatası elenir. 403 / 429 gibi cevaplar kalır (haber siteleri botları engelleyebilir; sayfa var demektir).
 * - SSRF koruması: ad bir kez çözülür, adreslerden biri yerel / özel ise bağlanılmaz; bağlantı çözülen IP'ye açılır. Böylece DNS'in sonradan değişmesi de (rebinding) işe yaramaz.
 *   Java'nın HttpClient'ı bağlanılacak IP'yi seçtirmediği için istek soket üzerinden gönderilir.
 * - Yalnızca durum satırı okunur, yönlendirme izlenmez; her adres 5 sn ile sınırlıdır ve adresler paralel denetlenir.
 */
@Component
public class SourceLinkChecker {

    private static final Duration TIMEOUT = Duration.ofSeconds(5);
    private static final int MAX_STATUS_LINE = 256;
    private static final String USER_AGENT = "Mozilla/5.0 (compatible; MatchForecastLinkCheck/1.0; +https://matchforecast.online)";
    private static final Log LOG = LogFactory.getLog(SourceLinkChecker.class);

    private final ExecutorService executor = Executors.newCachedThreadPool(runnable -> {
        Thread thread = new Thread(runnable, "source-link-check");
        thread.setDaemon(true);

        return thread;
    });

    /**
     * @param sources Kaynaklar
     * @return Açılabilen kaynaklar, aynı sırayla; hiçbir zaman exception fırlatmaz
     */
    public List<AbsenceSource> reachable(List<AbsenceSource> sources) {
        List<Future<Boolean>> checks = sources.stream().map(source -> executor.submit(() -> isReachable(source.url()))).toList();
        long deadline = System.nanoTime() + TIMEOUT.toNanos();
        List<AbsenceSource> result = new ArrayList<>();
        for (int i = 0; i < checks.size(); i++) {
            try {
                if (checks.get(i).get(Math.max(0, deadline - System.nanoTime()), TimeUnit.NANOSECONDS)) {
                    result.add(sources.get(i));
                }
            } catch (ExecutionException | TimeoutException ex) {
                checks.get(i).cancel(true);
                LOG.debug("Absence source " + sources.get(i).url() + " is not reachable; it is not shown.", ex);
            } catch (InterruptedException ex) {
                Thread.currentThread().interrupt();

                return result;
            }
        }

        return result;
    }

    /**
     * @param url Adres
     * @return Denetlenebilir adres; http / https değilse, özel portu ya da kullanıcı bilgisi varsa null
     */
    static URI checkable(String url) {
        URI uri;
        try {
            uri = URI.create(url);
        } catch (IllegalArgumentException ex) {
            return null;
        }

        boolean https = "https".equalsIgnoreCase(uri.getScheme());
        boolean defaultPort = uri.getPort() == -1 || uri.getPort() == (https ? 443 : 80);
        boolean http = https || "http".equalsIgnoreCase(uri.getScheme());

        return http && uri.getHost() != null && defaultPort && uri.getRawUserInfo() == null ? uri : null;
    }

    /**
     * @param address IP adresi
     * @return İnternete açık bir adresse true; yerel, özel, link-local (bulut metadata), CGNAT, multicast ve ayrılmış aralıklar false
     */
    static boolean isPublic(InetAddress address) {
        // IPv4'e eşlenmiş IPv6 adresini Java zaten Inet4Address olarak verir.
        byte[] raw = address.getAddress();
        int first = raw[0] & 0xFF;
        int second = raw[1] & 0xFF;
        if (address instanceof Inet4Address) {
            return !(first == 0 || first == 10 || first == 127
                || (first == 100 && second >= 64 && second <= 127)
                || (first == 169 && second == 254)
                || (first == 172 && second >= 16 && second <= 31)
                || (first == 192 && second == 168)
                || (first == 192 && second == 0 && raw[2] == 0)
                || (first == 198 && (second == 18 || second == 19))
                || first >= 224);
        }

        return !(address.isLoopbackAddress() || address.isAnyLocalAddress() || address.isLinkLocalAddress() || address.isSiteLocalAddress()
            || address.isMulticastAddress() || (first & 0xFE) == 0xFC);
    }

    private static boolean isReachable(String url) throws IOException {
        URI uri = checkable(url);
        if (uri == null) {
            return false;
        }

        String status = exchange(uri, TIMEOUT, socket -> {
            send(socket, uri, USER_AGENT, "*/*");

            return statusLine(socket);
        });

        return status != null && isFound(status);
    }

    /**
     * Açık bağlantıda istek gönderip cevabı okur.
     *
     * @param <T> Okunan cevap
     */
    @FunctionalInterface
    interface Exchange<T> {

        /**
         * @param socket Bağlantı (https'te şifreli)
         * @return Okunan cevap
         * @throws IOException Bağlantı kesilirse
         */
        T with(Socket socket) throws IOException;
    }

    /**
     * Adrese yalnızca açık internetteyse bağlanır (SSRF koruması): ad bir kez çözülür, bağlantı denetlenen IP'ye açılır.
     *
     * @param uri Denetlenmiş adres (checkable)
     * @param limit Bağlanma ve her okuma için süre
     * @param exchange İstek ve cevap
     * @param <T> Okunan cevap
     * @return Cevap; adres yerel ya da özelse null
     * @throws IOException Bağlanılamazsa
     */
    static <T> T exchange(URI uri, Duration limit, Exchange<T> exchange) throws IOException {
        String host = uri.getHost();
        InetAddress[] addresses = InetAddress.getAllByName(host);
        for (InetAddress address : addresses) {
            if (!isPublic(address)) {
                return null;
            }
        }

        boolean https = "https".equalsIgnoreCase(uri.getScheme());
        int timeout = (int) limit.toMillis();
        try (Socket plain = new Socket()) {
            plain.connect(new InetSocketAddress(addresses[0], https ? 443 : 80), timeout);
            plain.setSoTimeout(timeout);
            if (!https) {
                return exchange.with(plain);
            }

            try (SSLSocket secure = (SSLSocket) ((SSLSocketFactory) SSLSocketFactory.getDefault()).createSocket(plain, IDN.toASCII(host), 443, true)) {
                SSLParameters parameters = secure.getSSLParameters();
                parameters.setEndpointIdentificationAlgorithm("HTTPS");
                secure.setSSLParameters(parameters);

                return exchange.with(secure);
            }
        }
    }

    /**
     * GET isteği gönderir; toASCIIString satır sonu içermez, başlığa ek satır sızdırılamaz.
     *
     * @param socket Bağlantı
     * @param uri Adres
     * @param userAgent İstemci adı
     * @param accept İstenen içerik türü
     * @throws IOException Gönderilemezse
     */
    static void send(Socket socket, URI uri, String userAgent, String accept) throws IOException {
        URI ascii = URI.create(uri.toASCIIString());
        String path = ascii.getRawPath() == null || ascii.getRawPath().isEmpty() ? "/" : ascii.getRawPath();
        String target = ascii.getRawQuery() == null ? path : path + "?" + ascii.getRawQuery();
        socket.getOutputStream().write(("GET " + target + " HTTP/1.1\r\nHost: " + ascii.getHost() + "\r\nUser-Agent: " + userAgent
            + "\r\nAccept: " + accept + "\r\nConnection: close\r\n\r\n").getBytes(StandardCharsets.US_ASCII));
        socket.getOutputStream().flush();
    }

    // Durum satırı ("HTTP/1.1 200 OK").
    private static String statusLine(Socket socket) throws IOException {
        StringBuilder line = new StringBuilder();
        for (int c = socket.getInputStream().read(); c != -1 && c != '\n' && line.length() < MAX_STATUS_LINE; c = socket.getInputStream().read()) {
            line.append((char) c);
        }

        return line.toString();
    }

    /**
     * @param statusLine HTTP durum satırı
     * @return Geçerli bir cevapsa ve 404 / 410 değilse true
     */
    static boolean isFound(String statusLine) {
        String[] parts = statusLine.strip().split(" ");

        return parts.length >= 2 && parts[0].startsWith("HTTP/") && parts[1].matches("[1-5][0-9]{2}") && !parts[1].equals("404") && !parts[1].equals("410");
    }

    @PreDestroy
    void shutdown() {
        executor.shutdownNow();
    }
}
