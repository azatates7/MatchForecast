package com.matchforecast.backendv2.push;

import java.io.IOException;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.time.Clock;
import java.time.Duration;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * VAPID imzalı Web Push gönderimi; v1'deki WebPushSender ile aynı anahtarlar (Push__PublicKey / Push__PrivateKey) ve aynı bildirim gövdesi.
 * Push kapalıysa (anahtarlardan biri boş) hiçbir şey göndermez. Hata fırlatmaz: 404 / 410 => GONE (abonelik silinir), diğer hatalar loglanır => FAILED (tekrar denenmez).
 */
@Component
public class PushSender {

    private static final Log LOG = LogFactory.getLog(PushSender.class);
    private static final Duration VAPID_LIFETIME = Duration.ofHours(12);

    /**
     * Bildirim içeriği; service worker (sw.js) bu alanları okur. Url tıklanınca açılır, tag aynı maçın eski bildirimini değiştirir.
     *
     * @param title Başlık
     * @param body Metin
     * @param url Tıklanınca açılacak adres
     * @param tag Bildirim etiketi
     */
    public record PushMessage(String title, String body, String url, String tag) {
    }

    /**
     * Gönderim sonucu.
     */
    public enum Result {
        SENT,
        // Abonelik artık geçersiz (404 / 410): satır silinmeli.
        GONE,
        FAILED
    }

    private final HttpClient http = HttpClient.newBuilder().connectTimeout(Duration.ofSeconds(10)).build();
    private final JsonMapper json;
    private final Clock clock;
    private final String publicKey;
    private final String privateKey;
    private final String subject;
    private final int ttlMinutes;

    /**
     * @param json JSON eşleyici
     * @param clock Saat
     * @param publicKey VAPID açık anahtarı (base64url)
     * @param privateKey VAPID gizli anahtarı (base64url)
     * @param subject Push servisinin sorun olursa ulaşacağı adres
     * @param ttlMinutes Cihaz kapalıysa bildirimin bekletilme süresi
     */
    public PushSender(JsonMapper json, Clock clock, @Value("${Push__PublicKey:}") String publicKey, @Value("${Push__PrivateKey:}") String privateKey,
                      @Value("${Push__Subject:mailto:info@matchforecast.online}") String subject, @Value("${Push__TtlMinutes:30}") int ttlMinutes) {
        this.json = json;
        this.clock = clock;
        this.publicKey = publicKey == null ? "" : publicKey.trim();
        this.privateKey = privateKey == null ? "" : privateKey.trim();
        this.subject = subject;
        this.ttlMinutes = Math.max(1, ttlMinutes);
    }

    /**
     * @return Push açık mı (iki anahtar da dolu)
     */
    public boolean isEnabled() {
        return !publicKey.isEmpty() && !privateKey.isEmpty();
    }

    /**
     * @return VAPID açık anahtarı (tarayıcı abone olurken kullanır)
     */
    public String publicKey() {
        return publicKey;
    }

    /**
     * @param endpoint Aboneliğin push adresi
     * @param p256dh Tarayıcının açık anahtarı
     * @param auth Tarayıcının auth değeri
     * @param message Bildirim
     * @return Sonuç
     */
    public Result send(String endpoint, String p256dh, String auth, PushMessage message) {
        if (!isEnabled()) {
            return Result.FAILED;
        }

        try {
            URI uri = URI.create(endpoint);
            String audience = uri.getScheme() + "://" + uri.getHost();
            byte[] body = WebPushCrypto.encrypt(json.writeValueAsString(message).getBytes(StandardCharsets.UTF_8),
                WebPushCrypto.decode(p256dh), WebPushCrypto.decode(auth));
            HttpRequest request = HttpRequest.newBuilder(uri)
                .timeout(Duration.ofSeconds(30))
                .header("TTL", String.valueOf(ttlMinutes * 60))
                .header("Content-Encoding", "aes128gcm")
                .header("Content-Type", "application/octet-stream")
                .header("Authorization", WebPushCrypto.vapidAuthorization(audience, subject,
                    clock.instant().plus(VAPID_LIFETIME).getEpochSecond(), publicKey, privateKey))
                .POST(HttpRequest.BodyPublishers.ofByteArray(body))
                .build();
            HttpResponse<String> response = http.send(request, HttpResponse.BodyHandlers.ofString());
            int status = response.statusCode();
            if (status >= 200 && status < 300) {
                return Result.SENT;
            } else if (status == 404 || status == 410) {
                return Result.GONE;
            }

            LOG.warn("Push notification rejected with HTTP " + status + ": " + abbreviate(response.body()));

            return Result.FAILED;
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();

            return Result.FAILED;
        } catch (IOException | RuntimeException ex) {
            LOG.warn("Push notification could not be sent: " + ex.getMessage());

            return Result.FAILED;
        }
    }

    private static String abbreviate(String text) {
        return text == null || text.length() <= 300 ? text : text.substring(0, 300);
    }
}