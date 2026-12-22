package com.matchforecast.backendv2.forecasts;

import java.util.Optional;

import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.DeserializationFeature;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.cfg.DateTimeFeature;
import tools.jackson.databind.cfg.EnumFeature;
import tools.jackson.databind.json.JsonMapper;

/**
 * Kayıtlı tahmin JSON'unu okur; v1'in okuması gibi eski kayıtlara hoşgörülüdür.
 * - Kayıtta olmayan sayı 0, true / false alanı false olur (uygulamanın eşleyicisi bunda hata verir, eski tahmin hiç açılmazdı).
 * - Bilinmeyen alan atlanır, bilinmeyen istatistik adı null olur.
 * - Saatler kayıttaki dilimiyle (+03:00) kalır, UTC'ye çevrilmez.
 */
final class ForecastJson {

    private static final Log LOG = LogFactory.getLog(ForecastJson.class);

    private final JsonMapper json;

    /**
     * @param json Uygulamanın JSON eşleyicisi
     */
    ForecastJson(JsonMapper json) {
        this.json = json.rebuild()
            .disable(DeserializationFeature.FAIL_ON_NULL_FOR_PRIMITIVES, DeserializationFeature.FAIL_ON_UNKNOWN_PROPERTIES)
            .disable(DateTimeFeature.ADJUST_DATES_TO_CONTEXT_TIME_ZONE)
            .enable(EnumFeature.READ_UNKNOWN_ENUM_VALUES_AS_NULL)
            .build();
    }

    /**
     * @param text Tahmin JSON'u
     * @param fixtureId Maç numarası (log için)
     * @return Tahmin; okunamıyorsa boş
     */
    Optional<ForecastResult> read(String text, int fixtureId) {
        try {
            return Optional.ofNullable(json.readValue(text, ForecastResult.class));
        } catch (JacksonException ex) {
            return unreadable(fixtureId, ex);
        }
    }

    /**
     * @param node Önbellekteki tahmin
     * @param fixtureId Maç numarası (log için)
     * @return Tahmin; okunamıyorsa boş
     */
    Optional<ForecastResult> read(JsonNode node, int fixtureId) {
        try {
            return Optional.ofNullable(json.treeToValue(node, ForecastResult.class));
        } catch (JacksonException ex) {
            return unreadable(fixtureId, ex);
        }
    }

    private static Optional<ForecastResult> unreadable(int fixtureId, JacksonException ex) {
        LOG.warn("Saved forecast of fixture " + fixtureId + " could not be read: " + ex.getMessage());

        return Optional.empty();
    }
}
