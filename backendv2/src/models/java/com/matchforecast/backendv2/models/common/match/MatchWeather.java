package com.matchforecast.backendv2.models.common.match;

import java.util.List;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.fasterxml.jackson.annotation.JsonProperty;

/**
 * Başlama saatindeki hava; v1'deki MatchWeather ile aynı JSON (tahminde "weather").
 *
 * @param city Stat şehri
 * @param temperature Sıcaklık (°C)
 * @param precipitation Saatlik yağış (mm)
 * @param windSpeed Rüzgâr hızı (km/sa)
 * @param windGusts Rüzgâr hamlesi (km/sa); yoksa null
 * @param weatherCode WMO hava kodu; ekranda simge ve metin buna göre seçilir
 * @param conditions Zorlu koşul kodları; boşsa hava tahmini etkilememelidir
 */
@JsonIgnoreProperties(value = "severe", allowGetters = true)
public record MatchWeather(String city, double temperature, double precipitation, double windSpeed, Double windGusts, int weatherCode,
                           List<String> conditions) {

    public static final String HEAVY_RAIN = "heavyRain";
    public static final String SNOW = "snow";
    public static final String STORM = "storm";
    public static final String WIND = "wind";
    public static final String HEAT = "heat";
    public static final String COLD = "cold";

    /**
     * @return Zorlu koşul varsa true (ekrandaki uyarı için JSON'a da yazılır)
     */
    @JsonProperty("severe")
    public boolean severe() {
        return !conditions.isEmpty();
    }
}
