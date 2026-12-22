package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * Hava durumu ayarları (matchforecast.weather.*), v1'deki Weather:* değerleri; aynı ortam değişkenleriyle (Weather__*) ayarlanır.
 * Geocoding adresi CityDistances'tadır.
 *
 * @param enabled Hava durumu açık mı
 * @param forecastUrl Open-Meteo saatlik tahmin adresi
 * @param apiKey Ücretli Open-Meteo anahtarı; boşsa anahtarsız
 * @param heavyRainMm Yoğun yağmur eşiği (mm/sa)
 * @param strongWindKmh Sert rüzgâr eşiği (km/sa)
 * @param strongGustKmh Rüzgâr hamlesi eşiği (km/sa)
 * @param heatC Aşırı sıcak eşiği (°C)
 * @param coldC Aşırı soğuk eşiği (°C)
 */
@ConfigurationProperties("matchforecast.weather")
public record WeatherProperties(boolean enabled, String forecastUrl, String apiKey, double heavyRainMm, double strongWindKmh,
                                double strongGustKmh, double heatC, double coldC) {
}
