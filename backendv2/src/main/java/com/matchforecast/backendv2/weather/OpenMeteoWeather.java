package com.matchforecast.backendv2.weather;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.List;
import java.util.Optional;

import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.WeatherProperties;
import com.matchforecast.backendv2.geo.CityDistances.GeoPoint;
import com.matchforecast.backendv2.geo.CityDistances;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.MatchWeather;
import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.fasterxml.jackson.annotation.JsonProperty;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.RestClient;

/**
 * Stat şehrinde başlama saatindeki hava (Open-Meteo, anahtarsız); v1'deki OpenMeteoWeatherProvider.GetAsync ile aynı kurallar.
 * Şehrin koordinatı CityDistances'tan (30 gün önbellek), saatlik tahmin 1 saat önbelleklenir. Tahmin en çok 15 gün ilerisi için istenir.
 * Hiçbir zaman hata fırlatmaz: şehir yoksa, maç çok ilerideyse ya da istek başarısız olursa null (tahmin havasız üretilir).
 */
@Component
public class OpenMeteoWeather {

    static final Duration WEATHER_TTL = Duration.ofHours(1);
    static final int FORECAST_DAYS = 15;

    private static final Log LOG = LogFactory.getLog(OpenMeteoWeather.class);
    private static final DateTimeFormatter HOUR = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH':00'");
    private static final DateTimeFormatter KEY_HOUR = DateTimeFormatter.ofPattern("yyyyMMddHH");
    private static final String QUERY = "?latitude={latitude}&longitude={longitude}"
        + "&hourly=temperature_2m,precipitation,snowfall,weather_code,wind_speed_10m,wind_gusts_10m"
        + "&timezone=UTC&start_hour={start}&end_hour={end}";

    /**
     * @param hourly Saatlik değerler
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record ForecastResponse(Hourly hourly) {
    }

    /**
     * Tek saatlik dilim istendiği için ilk eleman başlama saatidir.
     *
     * @param temperature Sıcaklık
     * @param precipitation Yağış
     * @param snowfall Kar yağışı
     * @param weatherCode WMO kodu
     * @param windSpeed Rüzgâr
     * @param windGusts Hamle
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Hourly(@JsonProperty("temperature_2m") List<Double> temperature, List<Double> precipitation, List<Double> snowfall,
                  @JsonProperty("weather_code") List<Double> weatherCode, @JsonProperty("wind_speed_10m") List<Double> windSpeed,
                  @JsonProperty("wind_gusts_10m") List<Double> windGusts) {
    }

    private final RestClient rest;
    private final CityDistances cities;
    private final V2Cache cache;
    private final WeatherProperties properties;
    private final Clock clock;

    /**
     * @param cities Şehir koordinatları
     * @param cache V2 önbelleği
     * @param properties Hava durumu ayarları
     * @param clock Saat
     */
    public OpenMeteoWeather(CityDistances cities, V2Cache cache, WeatherProperties properties, Clock clock) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(5));
        requestFactory.setReadTimeout(Duration.ofSeconds(10));
        this.rest = RestClient.builder().requestFactory(requestFactory).build();
        this.cities = cities;
        this.cache = cache;
        this.properties = properties;
        this.clock = clock;
    }

    /**
     * @param match Maç
     * @return Başlama saatindeki hava; bilinmiyorsa null
     */
    public MatchWeather get(MatchSummary match) {
        String city = match.venueCity();
        OffsetDateTime kickoff = match.kickoff().withOffsetSameInstant(ZoneOffset.UTC);
        if (!properties.enabled() || city == null || city.isBlank() || kickoff.isAfter(OffsetDateTime.now(clock).plusDays(FORECAST_DAYS))) {
            return null;
        }

        try {
            String key = cacheKey(match);
            Optional<MatchWeather> cached = cache.get(key, MatchWeather.class);
            if (cached.isPresent()) {
                return cached.get();
            }

            GeoPoint point = cities.geocode(city, match.country() == null ? "" : match.country());
            MatchWeather weather = point == null ? null : parse(request(point, kickoff.format(HOUR)), city, properties);
            if (weather != null) {
                cache.set(key, weather, WEATHER_TTL);
            }

            return weather;
        } catch (RuntimeException ex) {
            LOG.warn("Weather could not be loaded for fixture " + match.id() + " (" + city + "): " + ex.getMessage());

            return null;
        }
    }

    /**
     * Maçın hava durumunu önbellekten siler ("Yeniden analiz et").
     *
     * @param match Maç
     */
    public void evict(MatchSummary match) {
        cache.delete(cacheKey(match));
    }

    private static String cacheKey(MatchSummary match) {
        return "weather:" + match.id() + ":" + match.kickoff().withOffsetSameInstant(ZoneOffset.UTC).format(KEY_HOUR);
    }

    private ForecastResponse request(GeoPoint point, String hour) {
        List<Object> variables = new ArrayList<>(List.of(point.latitude(), point.longitude(), hour, hour));
        String url = properties.forecastUrl() + QUERY;
        if (properties.apiKey() != null && !properties.apiKey().isBlank()) {
            url += "&apikey={key}";
            variables.add(properties.apiKey().trim());
        }

        return rest.get().uri(url, variables.toArray()).retrieve().body(ForecastResponse.class);
    }

    /**
     * @param response Open-Meteo cevabı
     * @param city Şehir
     * @param properties Zorlu koşul eşikleri
     * @return Hava; sıcaklık ya da hava kodu yoksa null
     */
    static MatchWeather parse(ForecastResponse response, String city, WeatherProperties properties) {
        if (response == null || response.hourly() == null) {
            return null;
        }

        Hourly hourly = response.hourly();
        Double temperature = first(hourly.temperature());
        Double code = first(hourly.weatherCode());
        if (temperature == null || code == null) {
            return null;
        }

        double precipitation = orZero(first(hourly.precipitation()));
        double wind = orZero(first(hourly.windSpeed()));
        Double gusts = first(hourly.windGusts());
        int wmo = code.intValue();

        return new MatchWeather(city, oneDecimal(temperature), oneDecimal(precipitation), Math.rint(wind),
            gusts == null ? null : Double.valueOf(Math.rint(gusts)), wmo,
            conditions(temperature, precipitation, orZero(first(hourly.snowfall())), wind, gusts, wmo, properties));
    }

    /**
     * Zorlu koşullar: fırtına (WMO 95-99), kar (yağış ya da WMO 71-77 / 85-86), yoğun yağmur (eşik ya da WMO 65 / 67 / 82), sert rüzgâr, aşırı sıcak / soğuk.
     * Sis ve hafif yağmur zorlu sayılmaz.
     *
     * @param temperature Sıcaklık (°C)
     * @param precipitation Yağış (mm/sa)
     * @param snowfall Kar yağışı (cm/sa)
     * @param wind Rüzgâr (km/sa)
     * @param gusts Hamle (km/sa); null olabilir
     * @param wmo WMO hava kodu
     * @param properties Eşikler
     * @return Koşul kodları
     */
    static List<String> conditions(double temperature, double precipitation, double snowfall, double wind, Double gusts, int wmo,
                                   WeatherProperties properties) {
        List<String> conditions = new ArrayList<>();
        if (wmo >= 95 && wmo <= 99) {
            conditions.add(MatchWeather.STORM);
        }

        if (snowfall > 0 || (wmo >= 71 && wmo <= 77) || wmo == 85 || wmo == 86) {
            conditions.add(MatchWeather.SNOW);
        } else if (precipitation >= properties.heavyRainMm() || wmo == 65 || wmo == 67 || wmo == 82) {
            conditions.add(MatchWeather.HEAVY_RAIN);
        }

        if (wind >= properties.strongWindKmh() || (gusts != null && gusts >= properties.strongGustKmh())) {
            conditions.add(MatchWeather.WIND);
        }

        if (temperature >= properties.heatC()) {
            conditions.add(MatchWeather.HEAT);
        } else if (temperature <= properties.coldC()) {
            conditions.add(MatchWeather.COLD);
        }

        return conditions;
    }

    private static Double first(List<Double> values) {
        return values == null || values.isEmpty() ? null : values.get(0);
    }

    private static double orZero(Double value) {
        return value == null ? 0 : value;
    }

    private static double oneDecimal(double value) {
        return Math.rint(value * 10) / 10;
    }
}
