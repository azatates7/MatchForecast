package com.matchforecast.backendv2.push;

import java.net.URI;
import java.net.URISyntaxException;
import java.time.Clock;
import java.time.OffsetDateTime;
import java.util.Collection;
import java.util.List;
import java.util.Locale;
import java.util.function.Function;

import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * Push abonelikleri (push_subscriptions, v1 ile aynı tablo) ve kullanıcılara bildirim; v1'deki PushController + PushNotifier.
 * - Kayıt endpoint'e göre upsert'tür: aynı tarayıcı başka hesapta abone olduysa bu kullanıcıya geçer.
 * - Bildirim kullanıcının tüm aboneliklerine (cihazlarına) abonelik dilinde gider; geçersiz abonelikler silinir, başarılı gönderimde last_sent_at güncellenir.
 */
@Service
public class PushNotifier {

    private static final int MAX_ENDPOINT_LENGTH = 1000;

    // Tarayıcıların push servisleri: sunucu bu adrese istek attığı için başka bir adres (iç ağ vb.) kabul edilmez. Chrome / Edge (FCM), Firefox, Safari, eski Edge.
    private static final List<String> PUSH_HOSTS = List.of(".googleapis.com", ".mozilla.com", ".push.apple.com", ".notify.windows.com");

    private record Subscription(int id, String endpoint, String p256dh, String auth, String language) {
    }

    private final JdbcClient jdbc;
    private final PushSender sender;
    private final Clock clock;

    /**
     * @param jdbc JDBC istemcisi
     * @param sender Web Push gönderici
     * @param clock Saat
     */
    public PushNotifier(JdbcClient jdbc, PushSender sender, Clock clock) {
        this.jdbc = jdbc;
        this.sender = sender;
        this.clock = clock;
    }

    /**
     * @param userId Kullanıcı
     * @param endpoint Push adresi (doğrulanmış)
     * @param p256dh Tarayıcının açık anahtarı
     * @param auth Tarayıcının auth değeri
     * @param language Tarayıcı dili; "en" ya da "de" ile başlıyorsa o dil, değilse tr
     */
    public void save(int userId, String endpoint, String p256dh, String auth, String language) {
        jdbc.sql("""
                INSERT INTO matchforecast.push_subscriptions (user_id, endpoint, p256dh, auth, language, created_at)
                VALUES (:userId, :endpoint, :p256dh, :auth, :language, :now)
                ON CONFLICT (endpoint) DO UPDATE SET user_id = EXCLUDED.user_id, p256dh = EXCLUDED.p256dh, auth = EXCLUDED.auth, language = EXCLUDED.language
                """)
            .param("userId", userId).param("endpoint", endpoint.trim()).param("p256dh", p256dh.trim()).param("auth", auth.trim())
            .param("language", language(language))
            .param("now", OffsetDateTime.now(clock))
            .update();
    }

    /**
     * @param language Tarayıcı dili (ör. "de-DE")
     * @return en, de ya da varsayılan olarak tr
     */
    static String language(String language) {
        String value = language == null ? "" : language.toLowerCase(Locale.ROOT);
        if (value.startsWith("en")) {
            return "en";
        }

        return value.startsWith("de") ? "de" : "tr";
    }

    /**
     * Yalnızca kendi aboneliğini siler.
     *
     * @param userId Kullanıcı
     * @param endpoint Push adresi
     */
    public void delete(int userId, String endpoint) {
        jdbc.sql("DELETE FROM matchforecast.push_subscriptions WHERE user_id = :userId AND endpoint = :endpoint")
            .param("userId", userId).param("endpoint", endpoint == null ? "" : endpoint.trim()).update();
    }

    /**
     * @param userIds Kullanıcılar
     * @param message Dile göre bildirim ("tr" / "en" / "de")
     * @return Gönderilen bildirim sayısı
     */
    public int notify(Collection<Integer> userIds, Function<String, PushSender.PushMessage> message) {
        if (!sender.isEnabled() || userIds.isEmpty()) {
            return 0;
        }

        List<Subscription> subscriptions = jdbc.sql("""
                SELECT id, endpoint, p256dh, auth, language FROM matchforecast.push_subscriptions WHERE user_id IN (:userIds)
                """)
            .param("userIds", List.copyOf(userIds))
            .query((rs, row) -> new Subscription(rs.getInt("id"), rs.getString("endpoint"), rs.getString("p256dh"), rs.getString("auth"),
                rs.getString("language")))
            .list();

        int sent = 0;
        for (Subscription subscription : subscriptions) {
            switch (sender.send(subscription.endpoint(), subscription.p256dh(), subscription.auth(), message.apply(subscription.language()))) {
                case SENT -> {
                    jdbc.sql("UPDATE matchforecast.push_subscriptions SET last_sent_at = :now WHERE id = :id")
                        .param("now", OffsetDateTime.now(clock)).param("id", subscription.id()).update();
                    sent++;
                }
                case GONE -> jdbc.sql("DELETE FROM matchforecast.push_subscriptions WHERE id = :id").param("id", subscription.id()).update();
                default -> {
                    // FAILED: loglandı, tekrar denenmez.
                }
            }
        }

        return sent;
    }

    /**
     * @param endpoint Push adresi
     * @param p256dh Tarayıcının açık anahtarı
     * @param auth Tarayıcının auth değeri
     * @return Abonelik geçerli mi; v1'deki Valid
     */
    public static boolean isValid(String endpoint, String p256dh, String auth) {
        return endpoint != null && !endpoint.isEmpty() && endpoint.length() <= MAX_ENDPOINT_LENGTH && isPushEndpoint(endpoint)
            && p256dh != null && !p256dh.isEmpty() && p256dh.length() <= 200
            && auth != null && !auth.isEmpty() && auth.length() <= 100;
    }

    /**
     * @param endpoint Push adresi
     * @return https, varsayılan port ve bilinen bir push servisi mi
     */
    static boolean isPushEndpoint(String endpoint) {
        URI uri;
        try {
            uri = new URI(endpoint.trim());
        } catch (URISyntaxException ex) {
            return false;
        }

        String host = uri.getHost();

        return uri.isAbsolute() && "https".equalsIgnoreCase(uri.getScheme()) && (uri.getPort() == -1 || uri.getPort() == 443) && host != null
            && PUSH_HOSTS.stream().anyMatch(suffix -> host.toLowerCase(Locale.ROOT).endsWith(suffix));
    }
}