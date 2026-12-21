package com.matchforecast.backendv2.messaging;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.Date;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.function.BiPredicate;

import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.web.Lang;
import com.rabbitmq.client.Channel;
import com.rabbitmq.client.GetResponse;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.amqp.AmqpException;
import org.springframework.amqp.core.Message;
import org.springframework.amqp.core.MessageDeliveryMode;
import org.springframework.amqp.core.MessageProperties;
import org.springframework.amqp.rabbit.core.RabbitTemplate;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * Yönetim panelindeki DLQ sekmesi için RabbitMQ DLQ okuma ve yeniden işleme; v1'deki RabbitMqDlqService ile aynı kurallar ve gövde (panel aynı ekranı kullanır).
 * - Okuma: DLQ'daki mesajlar onaylanmadan (basicGet, autoAck=false) alınır ve işlem sonunda kuyruğa geri bırakılır; okuma hiçbir mesajı silmez. Kuyruk FIFO olduğu için en eski MAX_MESSAGES kadar mesaj okunur; daha fazlası varsa truncated=true.
 * - Kayıt kimliği: tüketicinin DLQ'ya taşırken eklediği dlq-id başlığı (panelde offset, partition 0).
 * - Yeniden işleme: mesaj olduğu gibi (gövde ve başlıklar; error ve dlq-id hariç, replayed-from eklenir) ana kuyruğa yazılır ve DLQ'dan onaylanarak silinir. Tekrar başarısız olursa tüketici (v1 ya da v2) onu yeni kimlikle yeniden DLQ'ya taşır.
 * - Silme: tek kayıt kalıcı olarak kaldırılır; "tümünü sil" kuyruğu boşaltır.
 * DLQ v1 ile ortaktır: iki panel aynı kuyruğu gösterir.
 */
@Service
public class DlqAdmin {

    public static final String BROKER = "RabbitMQ";
    public static final int MAX_MESSAGES = 200;
    public static final String REPLAYED_FROM_HEADER = "replayed-from";
    // Bilerek bozuk (maç bilgisi yok) test mesajı; v1'deki KafkaDlqService.TestMessageBody.
    public static final String TEST_MESSAGE_BODY = "{\"dlqTest\":true}";
    private static final int PREVIEW_LENGTH = 300;
    private static final long CONFIRM_TIMEOUT_MILLIS = 5_000;
    // Okunamayan zaman damgası; v1'deki DateTimeOffset.MinValue.
    private static final OffsetDateTime MIN_TIMESTAMP = OffsetDateTime.of(1, 1, 1, 0, 0, 0, 0, ZoneOffset.UTC);
    private static final Log LOG = LogFactory.getLog(DlqAdmin.class);

    private final RabbitTemplate rabbit;
    private final JsonMapper json;
    private final boolean enabled;
    private final String queue;
    private final String dlqQueue;

    /**
     * DLQ özeti; v1'deki KafkaDlqReportResponse.
     *
     * @param enabled RabbitMQ açık mı
     * @param topic DLQ kuyruğunun adı
     * @param total DLQ'daki mesaj
     * @param pending Bekleyen (yeniden işlenen DLQ'dan silindiği için total ile aynı)
     * @param truncated Listede gösterilenden fazla mesaj var mı
     * @param messages Kayıtlar (en yeni önce)
     * @param broker "RabbitMQ"
     */
    public record Report(boolean enabled, String topic, int total, int pending, boolean truncated, List<Entry> messages, String broker) {
    }

    /**
     * DLQ kaydı; v1'deki KafkaDlqMessageResponse.
     *
     * @param partition Her zaman 0
     * @param offset DLQ kimliği (dlq-id)
     * @param timestamp DLQ'ya yazıldığı an
     * @param fixtureId Maç numarası (fixture-id başlığı)
     * @param match "Ev – Deplasman"; gövde okunamazsa null
     * @param kickoff Başlama zamanı; gövde okunamazsa null
     * @param error Hata nedeni (error başlığı)
     * @param preview Gövde okunamazsa ilk 300 karakteri
     * @param replayedAt RabbitMQ'da her zaman null (yeniden işlenen kayıt silinir)
     */
    public record Entry(int partition, long offset, OffsetDateTime timestamp, int fixtureId, String match, OffsetDateTime kickoff, String error,
                        String preview, OffsetDateTime replayedAt) {
    }

    /**
     * @param replayed Yeniden gönderilen
     * @param skipped Atlanan (RabbitMQ'da her zaman 0)
     * @param failed Gönderilemeyen
     */
    public record ReplayResult(int replayed, int skipped, int failed) {
    }

    /**
     * @param broker "RabbitMQ"
     * @param destination Test mesajının yazıldığı kuyruk
     */
    public record TestResult(String broker, String destination) {
    }

    /**
     * Kullanıcıya gösterilecek hata (409 kapalı, 404 kayıt yok).
     */
    public static final class DlqException extends RuntimeException {

        private final HttpStatus status;

        /**
         * @param status HTTP kodu
         * @param message Kullanıcıya gösterilecek mesaj
         */
        public DlqException(HttpStatus status, String message) {
            super(message);
            this.status = status;
        }

        /**
         * @return HTTP kodu
         */
        public HttpStatus status() {
            return status;
        }
    }

    /**
     * @param rabbit RabbitMQ istemcisi
     * @param json JSON eşleyici
     * @param enabled RabbitMq__Enabled
     * @param queue Ana kuyruk
     * @param dlqQueue DLQ
     */
    public DlqAdmin(RabbitTemplate rabbit, JsonMapper json, @Value("${matchforecast.rabbitmq.enabled:false}") boolean enabled,
                    @Value("${matchforecast.rabbitmq.queue}") String queue, @Value("${matchforecast.rabbitmq.dlq-queue}") String dlqQueue) {
        this.rabbit = rabbit;
        this.json = json;
        this.enabled = enabled;
        this.queue = queue;
        this.dlqQueue = dlqQueue;
    }

    /**
     * @return DLQ'daki en eski 200 kayıt (en yeni önce gösterilir); RabbitMQ kapalıysa enabled=false
     */
    public Report report() {
        if (!enabled) {
            return new Report(false, dlqQueue, 0, 0, false, List.of(), BROKER);
        }

        return rabbit.execute(channel -> {
            int total = (int) channel.messageCount(dlqQueue);
            List<Entry> messages = new ArrayList<>();
            List<Long> unacked = new ArrayList<>();
            try {
                for (int i = 0; i < Math.min(total, MAX_MESSAGES); i++) {
                    GetResponse response = channel.basicGet(dlqQueue, false);
                    if (response == null) {
                        break;
                    }

                    unacked.add(response.getEnvelope().getDeliveryTag());
                    messages.add(entry(new String(response.getBody(), StandardCharsets.UTF_8), response.getProps().getHeaders(),
                        response.getProps().getTimestamp()));
                }
            } finally {
                requeue(channel, unacked);
            }

            return new Report(true, dlqQueue, total, total, total > messages.size(),
                messages.stream().sorted(Comparator.comparing(Entry::timestamp).reversed()).toList(), BROKER);
        });
    }

    /**
     * @param offset DLQ kimliği
     * @return Sonuç (gönderilemezse failed=1, kayıt DLQ'da kalır)
     * @throws DlqException Kayıt bulunamazsa (404) ya da RabbitMQ kapalıysa (409)
     */
    public ReplayResult replay(long offset) {
        ensureEnabled();
        boolean[] replayed = {false};
        boolean found = withMessage(offset, (body, headers) -> {
            replayed[0] = tryReplay(body, headers);

            return replayed[0];
        });
        if (!found) {
            throw new DlqException(HttpStatus.NOT_FOUND, Lang.t(
                "Kayıt bulunamadı; silinmiş ya da yeniden işlenmiş olabilir.", "Message not found; it may have been deleted or reprocessed."));
        }

        return replayed[0] ? new ReplayResult(1, 0, 0) : new ReplayResult(0, 0, 1);
    }

    /**
     * Kuyruktaki tüm kayıtları sırayla ana kuyruğa geri gönderir; gönderilemeyen DLQ'da kalır.
     *
     * @return Sonuç
     */
    public ReplayResult replayAll() {
        ensureEnabled();

        return rabbit.execute(channel -> {
            int total = (int) channel.messageCount(dlqQueue);
            int replayed = 0;
            int failed = 0;
            List<Long> unacked = new ArrayList<>();
            try {
                for (int i = 0; i < total; i++) {
                    GetResponse response = channel.basicGet(dlqQueue, false);
                    if (response == null) {
                        break;
                    }

                    long tag = response.getEnvelope().getDeliveryTag();
                    if (tryReplay(new String(response.getBody(), StandardCharsets.UTF_8), response.getProps().getHeaders())) {
                        channel.basicAck(tag, false);
                        replayed++;
                    } else {
                        unacked.add(tag);
                        failed++;
                    }
                }
            } finally {
                requeue(channel, unacked);
            }

            return new ReplayResult(replayed, 0, failed);
        });
    }

    /**
     * Tek kaydı DLQ'dan kalıcı olarak kaldırır.
     *
     * @param offset DLQ kimliği
     * @throws DlqException Kayıt bulunamazsa (404) ya da RabbitMQ kapalıysa (409)
     */
    public void dismiss(long offset) {
        ensureEnabled();
        if (!withMessage(offset, (body, headers) -> true)) {
            throw new DlqException(HttpStatus.NOT_FOUND, Lang.t("Kayıt bulunamadı.", "Message not found."));
        }

        LOG.info("RabbitMQ DLQ message " + offset + " deleted from the admin panel.");
    }

    /**
     * @return Silinen mesaj sayısı
     */
    public int purge() {
        ensureEnabled();
        int deleted = rabbit.execute(channel -> channel.queuePurge(dlqQueue).getMessageCount());
        LOG.warn("RabbitMQ DLQ purged from the admin panel: " + deleted + " messages deleted.");

        return deleted;
    }

    /**
     * Bilerek bozuk test mesajını ana kuyruğa yazar; tüketici onu kaydedemez ve birkaç saniye içinde DLQ'ya taşır (uçtan uca deneme).
     *
     * @return Kuyruk bilgisi
     */
    public TestResult sendTest() {
        ensureEnabled();
        Map<String, Object> headers = new HashMap<>();
        headers.put(ForecastMessaging.EVENT_TYPE_HEADER, ForecastMessaging.FORECAST_GENERATED);
        headers.put(ForecastMessaging.SCHEMA_VERSION_HEADER, ForecastMessaging.SCHEMA_VERSION);
        headers.put(ForecastMessaging.FIXTURE_ID_HEADER, 0);
        publish(TEST_MESSAGE_BODY, headers);
        LOG.warn("DLQ test message sent to " + queue + " from the admin panel.");

        return new TestResult(BROKER, queue);
    }

    /**
     * Kimliği verilen kaydı bulur ve işlemi uygular; işlem true dönerse kayıt DLQ'dan silinir (ack). Okunan diğer kayıtlar kuyruğa geri bırakılır.
     *
     * @param dlqId DLQ kimliği
     * @param action Gövde ve başlıklarla yapılacak işlem
     * @return Kayıt bulundu mu
     */
    private boolean withMessage(long dlqId, BiPredicate<String, Map<String, Object>> action) {
        Boolean found = rabbit.execute(channel -> {
            int total = (int) channel.messageCount(dlqQueue);
            List<Long> unacked = new ArrayList<>();
            try {
                for (int i = 0; i < total; i++) {
                    GetResponse response = channel.basicGet(dlqQueue, false);
                    if (response == null) {
                        break;
                    }

                    long tag = response.getEnvelope().getDeliveryTag();
                    Map<String, Object> headers = response.getProps().getHeaders();
                    Long id = readLong(headers, ForecastMessaging.DLQ_ID_HEADER);
                    if (id == null || id != dlqId) {
                        unacked.add(tag);
                        continue;
                    }

                    if (action.test(new String(response.getBody(), StandardCharsets.UTF_8), headers)) {
                        channel.basicAck(tag, false);
                    } else {
                        unacked.add(tag);
                    }

                    return true;
                }

                return false;
            } finally {
                requeue(channel, unacked);
            }
        });

        return Boolean.TRUE.equals(found);
    }

    /**
     * @param body Gövde
     * @param original DLQ kaydının başlıkları
     * @return Ana kuyruğa yazıldıysa true
     */
    private boolean tryReplay(String body, Map<String, Object> original) {
        Map<String, Object> headers = new HashMap<>(original == null ? Map.of() : original);
        headers.remove(ForecastMessaging.ERROR_HEADER);
        headers.remove(ForecastMessaging.DLQ_ID_HEADER);
        Long dlqId = readLong(original, ForecastMessaging.DLQ_ID_HEADER);
        headers.put(REPLAYED_FROM_HEADER, dlqQueue + "#" + (dlqId == null ? "" : dlqId));
        try {
            publish(body, headers);
            LOG.info("RabbitMQ DLQ message " + dlqId + " replayed to " + queue + ".");

            return true;
        } catch (AmqpException ex) {
            LOG.error("RabbitMQ DLQ message " + dlqId + " could not be replayed.", ex);

            return false;
        }
    }

    /**
     * Ana kuyruğa (varsayılan exchange, routing key = kuyruk) broker onayıyla yazar; zaman damgası v1'deki gibi şimdi.
     */
    private void publish(String body, Map<String, Object> headers) {
        MessageProperties properties = new MessageProperties();
        properties.setContentType(MessageProperties.CONTENT_TYPE_JSON);
        properties.setDeliveryMode(MessageDeliveryMode.PERSISTENT);
        properties.setTimestamp(new Date());
        headers.forEach(properties::setHeader);
        Message message = new Message(body.getBytes(StandardCharsets.UTF_8), properties);
        rabbit.invoke(operations -> {
            operations.send("", queue, message);
            operations.waitForConfirmsOrDie(CONFIRM_TIMEOUT_MILLIS);

            return true;
        });
    }

    /**
     * Onaylanmayan mesajları kuyruğa geri bırakır (kanal önbellekte yeniden kullanıldığı için kapanmasına güvenilmez).
     */
    private static void requeue(Channel channel, List<Long> tags) throws IOException {
        for (Long tag : tags) {
            channel.basicNack(tag, false, true);
        }
    }

    private void ensureEnabled() {
        if (!enabled) {
            throw new DlqException(HttpStatus.CONFLICT, Lang.t("RabbitMQ kapalı.", "RabbitMQ is disabled."));
        }
    }

    /**
     * DLQ mesajını panel satırına çevirir: kimlik dlq-id başlığından, maç bilgisi gövdeden (okunamazsa gövdenin başı), hata nedeni error başlığından.
     *
     * @param body Gövde
     * @param headers Başlıklar
     * @param timestamp Mesajın yazılma zamanı; yoksa null
     * @return Panel satırı
     */
    Entry entry(String body, Map<String, Object> headers, Date timestamp) {
        String match = null;
        OffsetDateTime kickoff = null;
        String preview = null;
        Map<?, ?> forecastMatch = forecastMatch(body);
        if (forecastMatch != null) {
            match = forecastMatch.get("homeTeam") + " – " + forecastMatch.get("awayTeam");
            kickoff = forecastMatch.get("kickoff") instanceof String text ? parse(text) : null;
        } else {
            preview = body.length() > PREVIEW_LENGTH ? body.substring(0, PREVIEW_LENGTH) + "…" : body;
        }

        Long dlqId = readLong(headers, ForecastMessaging.DLQ_ID_HEADER);
        Long fixtureId = readLong(headers, ForecastMessaging.FIXTURE_ID_HEADER);
        OffsetDateTime at = timestamp == null || timestamp.getTime() <= 0 ? MIN_TIMESTAMP
            : timestamp.toInstant().atZone(MatchProvider.ISTANBUL).toOffsetDateTime();

        return new Entry(0, dlqId == null ? 0 : dlqId, at, fixtureId == null ? 0 : fixtureId.intValue(), match, kickoff,
            readHeader(headers, ForecastMessaging.ERROR_HEADER), preview, null);
    }

    /**
     * @param body Gövde
     * @return Tahmin gövdesinin "match" alanı; gövde JSON değilse ya da maç yoksa null (v1'deki Describe)
     */
    private Map<?, ?> forecastMatch(String body) {
        try {
            Object root = json.readValue(body, Object.class);

            return root instanceof Map<?, ?> map && map.get("match") instanceof Map<?, ?> m ? m : null;
        } catch (JacksonException ex) {
            return null;
        }
    }

    private static OffsetDateTime parse(String text) {
        try {
            return OffsetDateTime.parse(text);
        } catch (DateTimeParseException ex) {
            return null;
        }
    }

    /**
     * @param headers Başlıklar
     * @param name Başlık
     * @return Metin değeri (RabbitMQ metinleri LongString olarak verir); yoksa null
     */
    static String readHeader(Map<String, Object> headers, String name) {
        Object value = headers == null ? null : headers.get(name);
        if (value == null) {
            return null;
        }

        return value instanceof byte[] bytes ? new String(bytes, StandardCharsets.UTF_8) : value.toString();
    }

    /**
     * @param headers Başlıklar
     * @param name Başlık
     * @return Sayı değeri; yoksa ya da sayı değilse null
     */
    static Long readLong(Map<String, Object> headers, String name) {
        String text = readHeader(headers, name);
        try {
            return text == null ? null : Long.valueOf(text.strip());
        } catch (NumberFormatException ex) {
            return null;
        }
    }
}