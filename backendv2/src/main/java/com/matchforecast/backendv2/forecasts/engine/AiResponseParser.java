package com.matchforecast.backendv2.forecasts.engine;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.web.Lang;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.http.HttpStatus;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.MapperFeature;
import tools.jackson.databind.json.JsonMapper;

/**
 * Modelin cevabını okur; v1'deki ForecastService.Parse ile aynı kurallar.
 * Model kurala uymayıp ```json bloğu veya ön metin eklerse ilk "{" ile son "}" arası alınır.
 * Alan adları büyük / küçük harfe duyarsız, sayılar metin olarak da okunur (v1'deki JsonOpts gibi).
 */
public final class AiResponseParser {

    private static final Logger log = LoggerFactory.getLogger(AiResponseParser.class);

    private static final JsonMapper JSON = JsonMapper.builder()
        .enable(MapperFeature.ACCEPT_CASE_INSENSITIVE_PROPERTIES)
        .build();

    private AiResponseParser() {
    }

    /**
     * Modelin cevabını okur.
     *
     * @param raw Modelin ham cevabı
     * @return Beklenen değerler
     * @throws ForecastException Cevap JSON içermiyorsa ya da okunamıyorsa (502)
     */
    public static AiStatsResponse parse(String raw) {
        int start = raw == null ? -1 : raw.indexOf('{');
        int end = raw == null ? -1 : raw.lastIndexOf('}');
        if (start < 0 || end <= start) {
            log.warn("AI response does not contain valid JSON bounds. Raw: {}", raw);
            throw new ForecastException(HttpStatus.BAD_GATEWAY, Lang.t(
                "Yapay zeka cevabı JSON içermiyor.", "The AI response does not contain JSON."));
        }

        try {
            AiStatsResponse response = JSON.readValue(raw.substring(start, end + 1), AiStatsResponse.class);
            if (response == null) {
                throw new IllegalStateException("empty");
            }

            return response;
        } catch (JacksonException | IllegalStateException ex) {
            log.warn("AI JSON parse failed. Raw: {}", raw, ex);
            throw new ForecastException(HttpStatus.BAD_GATEWAY, Lang.t(
                "Yapay zeka cevabı okunamadı, tekrar deneyin.", "The AI response could not be read, please try again."));
        }
    }
}