package com.matchforecast.backendv2.forecasts;

import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;

import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import tools.jackson.databind.json.JsonMapper;

/**
 * Testlerde kullanılan tahminler; kayıtlı tahminle aynı yoldan (ForecastJson) okunur, yazılmayan alanlar boş kalır.
 */
public final class ForecastSamples {

    // Bütün alanları dolu kayıt ve sonradan eklenen alanları olmayan ilk sürüm kaydı.
    public static final String FULL = "/forecast-full.json";
    public static final String OLD = "/forecast-old.json";

    private ForecastSamples() {
    }

    /**
     * @param text Tahmin JSON'u
     * @return Tahmin
     */
    public static ForecastResult read(String text) {
        return new ForecastJson(JsonMapper.builder().build()).read(text, 0).orElseThrow();
    }

    /**
     * @param name FULL ya da OLD
     * @return Dosyadaki JSON
     */
    public static String text(String name) {
        try (InputStream stream = ForecastSamples.class.getResourceAsStream(name)) {
            return new String(stream.readAllBytes(), StandardCharsets.UTF_8);
        } catch (IOException ex) {
            throw new IllegalStateException(ex);
        }
    }
}
