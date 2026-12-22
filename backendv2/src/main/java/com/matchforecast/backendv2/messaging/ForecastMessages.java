package com.matchforecast.backendv2.messaging;

import java.time.OffsetDateTime;
import java.time.format.DateTimeParseException;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * Mesaj gövdesi ve başlıklarının okunması; biçim v1'deki Kafka mesajıyla aynı.
 * Gövde: ForecastResult JSON'u (camelCase), API yanıtı ve forecasts.result_json ile aynı; kayıt için yalnızca maç bilgisi ve generatedAt okunur, gövde olduğu gibi saklanır.
 */
public final class ForecastMessages {

    /**
     * V1'deki ForecastRequestKind adları; forecast_requests.kind kolonuna bu adlar yazılır.
     */
    static final Set<String> KINDS = Set.of("Generated", "View", "SecondHalf", "Refresh");

    private ForecastMessages() {
    }

    /**
     * Mesaj okunamadı veya eksik; tekrar denemek işe yaramaz, doğrudan DLQ'ya gider.
     */
    public static final class InvalidMessageException extends RuntimeException {

        /**
         * @param message Sebep
         */
        public InvalidMessageException(String message) {
            super(message);
        }
    }

    /**
     * Tahmin gövdesinden kayıt için gereken alanlar.
     *
     * @param match Maç bilgisi
     * @param generatedAt Tahminin üretildiği an
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record ForecastPayload(MatchInfo match, OffsetDateTime generatedAt) {
    }

    /**
     * V1'deki MatchSummary'nin kayıtta kullanılan alanları.
     *
     * @param id Maç (fixture) numarası
     * @param kickoff Başlama zamanı
     * @param league Lig
     * @param country Ülke
     * @param homeTeam Ev sahibi
     * @param awayTeam Deplasman
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record MatchInfo(Integer id, OffsetDateTime kickoff, String league, String country, String homeTeam, String awayTeam) {
    }

    /**
     * Görüntüleme olayı (v1'deki ForecastView).
     *
     * @param fixtureId Maç numarası
     * @param kickoff Başlama zamanı
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record ForecastViewPayload(Integer fixtureId, OffsetDateTime kickoff) {
    }

    /**
     * İşlem bilgisi (forecast_requests satırı); başlıklarda taşınır.
     *
     * @param uniqueId Üretimde verilen benzersiz kimlik (tekrar gelen mesaj ikinci satır oluşturmaz)
     * @param initiatedBy Başlatan (kullanıcı adı, "scheduler", "system"...)
     * @param requestedAt İstek zamanı
     * @param kind Generated / View / SecondHalf
     */
    public record RequestInfo(UUID uniqueId, String initiatedBy, OffsetDateTime requestedAt, String kind) {
    }

    /**
     * Tahmin gövdesini okur; maç bilgisi eksikse mesaj bozuk sayılır.
     *
     * @param json Mesaj gövdesi
     * @param mapper JSON eşleyici
     * @return Kayıt alanları
     */
    public static ForecastPayload readForecast(String json, JsonMapper mapper) {
        ForecastPayload payload;
        try {
            payload = mapper.readValue(json, ForecastPayload.class);
        } catch (JacksonException ex) {
            throw new InvalidMessageException("Forecast message is not valid JSON: " + ex.getMessage());
        }

        MatchInfo match = payload == null ? null : payload.match();
        if (match == null || match.id() == null || match.id() <= 0 || match.kickoff() == null || payload.generatedAt() == null
            || match.league() == null || match.country() == null || match.homeTeam() == null || match.awayTeam() == null) {
            throw new InvalidMessageException("Forecast message has no complete match information.");
        }

        return payload;
    }

    /**
     * Görüntüleme gövdesini okur.
     *
     * @param json Mesaj gövdesi
     * @param mapper JSON eşleyici
     * @return Görüntüleme
     */
    public static ForecastViewPayload readView(String json, JsonMapper mapper) {
        ForecastViewPayload view;
        try {
            view = mapper.readValue(json, ForecastViewPayload.class);
        } catch (JacksonException ex) {
            throw new InvalidMessageException("Forecast view message is not valid JSON: " + ex.getMessage());
        }

        if (view == null || view.fixtureId() == null || view.fixtureId() <= 0 || view.kickoff() == null) {
            throw new InvalidMessageException("Forecast view message has no fixture id or kickoff.");
        }

        return view;
    }

    /**
     * İşlem bilgisini başlıklardan okur; v1'deki ReadRequest ile aynı kural.
     * Request-id yoksa veya geçersizse null (tahmin yine kaydedilir, yalnızca işlem satırı yazılmaz); başlatan yoksa "system", zaman yoksa şimdi.
     *
     * @param headers Mesaj başlıkları
     * @param now Şu an
     * @return İşlem bilgisi veya null
     */
    public static RequestInfo readRequest(Map<String, Object> headers, OffsetDateTime now) {
        UUID id;
        try {
            id = UUID.fromString(header(headers, ForecastMessaging.REQUEST_ID_HEADER));
        } catch (IllegalArgumentException | NullPointerException ex) {
            return null;
        }

        OffsetDateTime requestedAt;
        try {
            requestedAt = OffsetDateTime.parse(header(headers, ForecastMessaging.REQUESTED_AT_HEADER));
        } catch (DateTimeParseException | NullPointerException ex) {
            requestedAt = now;
        }

        String kind = header(headers, ForecastMessaging.REQUEST_KIND_HEADER);
        String initiatedBy = header(headers, ForecastMessaging.INITIATED_BY_HEADER);
        if (initiatedBy == null || initiatedBy.isEmpty()) {
            initiatedBy = "system";
        } else if (initiatedBy.length() > 100) {
            initiatedBy = initiatedBy.substring(0, 100);
        }

        return new RequestInfo(id, initiatedBy, requestedAt, KINDS.contains(kind) ? kind : "Generated");
    }

    /**
     * Başlık değerini metin olarak okur.
     *
     * @param headers Başlıklar
     * @param name Başlık adı
     * @return Değer; yoksa null
     */
    public static String header(Map<String, Object> headers, String name) {
        Object value = headers == null ? null : headers.get(name);

        return value == null ? null : value.toString();
    }
}