package com.matchforecast.backendv2.geo;

import java.time.Duration;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Optional;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.cache.V2Cache;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.RestClient;

/**
 * İki şehir arasındaki kuş uçuşu mesafe; v1'deki OpenMeteoWeatherProvider.DistanceKmAsync ile aynı kaynak ve kural.
 * Şehir koordinatı Open-Meteo geocoding'den (anahtarsız, ücretsiz) bulunur ve 30 gün önbelleklenir; aynı adlı şehirlerde ülkesi eşleşen sonuç, yoksa ilk sonuç seçilir.
 * Hiçbir zaman hata fırlatmaz: şehir bulunamazsa ya da istek başarısız olursa null (yolculuk türü boş kalır).
 */
@Component
public class CityDistances {

    static final Duration GEO_TTL = Duration.ofDays(30);
    static final double EARTH_RADIUS_KM = 6371;

    private static final Log LOG = LogFactory.getLog(CityDistances.class);

    // API-Football ülke adları Open-Meteo'dakinden farklı olabilir (England => United Kingdom).
    private static final Map<String, List<String>> COUNTRY_ALIASES = Map.of(
        "england", List.of("United Kingdom"),
        "scotland", List.of("United Kingdom"),
        "wales", List.of("United Kingdom"),
        "northern-ireland", List.of("United Kingdom"),
        "turkey", List.of("Türkiye", "Turkey"),
        "usa", List.of("United States"),
        "czech-republic", List.of("Czechia"),
        "south-korea", List.of("South Korea"));

    /**
     * @param latitude Enlem
     * @param longitude Boylam
     */
    public record GeoPoint(double latitude, double longitude) {
    }

    /**
     * @param results Sonuçlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record GeocodingResponse(List<Place> results) {
    }

    /**
     * @param latitude Enlem
     * @param longitude Boylam
     * @param country Ülke
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record Place(Double latitude, Double longitude, String country) {
    }

    private final RestClient rest;
    private final V2Cache cache;
    private final String geocodingUrl;
    private final String apiKey;

    /**
     * @param cache V2 önbelleği
     * @param geocodingUrl Open-Meteo geocoding adresi (Weather__GeocodingUrl)
     * @param apiKey Ücretli Open-Meteo anahtarı (Weather__ApiKey); boşsa anahtarsız
     */
    public CityDistances(V2Cache cache, @Value("${Weather__GeocodingUrl:https://geocoding-api.open-meteo.com/v1/search}") String geocodingUrl,
                         @Value("${Weather__ApiKey:}") String apiKey) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(5));
        requestFactory.setReadTimeout(Duration.ofSeconds(10));
        this.rest = RestClient.builder().requestFactory(requestFactory).build();
        this.cache = cache;
        this.geocodingUrl = geocodingUrl;
        this.apiKey = apiKey == null ? "" : apiKey.trim();
    }

    /**
     * @param fromCity Başlangıç şehri
     * @param toCity Varış şehri
     * @return Mesafe (km); şehirlerden biri bulunamazsa ya da hata olursa null
     */
    public Double distanceKm(String fromCity, String toCity) {
        try {
            GeoPoint from = geocode(fromCity, "");
            GeoPoint to = from == null ? null : geocode(toCity, "");

            return to == null ? null : haversineKm(from.latitude(), from.longitude(), to.latitude(), to.longitude());
        } catch (RuntimeException ex) {
            LOG.warn("Distance between " + fromCity + " and " + toCity + " could not be calculated: " + ex.getMessage());

            return null;
        }
    }

    /**
     * Kuş uçuşu mesafe (Dünya yarıçapı 6371 km).
     *
     * @param lat1 Birinci noktanın enlemi
     * @param lon1 Birinci noktanın boylamı
     * @param lat2 İkinci noktanın enlemi
     * @param lon2 İkinci noktanın boylamı
     * @return Mesafe (km)
     */
    public static double haversineKm(double lat1, double lon1, double lat2, double lon2) {
        double dLat = Math.toRadians(lat2 - lat1);
        double dLon = Math.toRadians(lon2 - lon1);
        double h = Math.sin(dLat / 2) * Math.sin(dLat / 2)
            + Math.cos(Math.toRadians(lat1)) * Math.cos(Math.toRadians(lat2)) * Math.sin(dLon / 2) * Math.sin(dLon / 2);

        return 2 * EARTH_RADIUS_KM * Math.asin(Math.sqrt(h));
    }

    /**
     * Şehrin koordinatı (30 gün önbellek).
     *
     * @param city Şehir
     * @param country Ülke (API-Football adı); boşsa ilk sonuç
     * @return Koordinat; bulunamazsa null
     */
    public GeoPoint geocode(String city, String country) {
        String key = "geo:" + city.toLowerCase(Locale.ROOT) + "|" + country.toLowerCase(Locale.ROOT);
        Optional<GeoPoint> cached = cache.get(key, GeoPoint.class);
        if (cached.isPresent()) {
            return cached.get();
        }

        GeocodingResponse response = rest.get()
            .uri(geocodingUrl + "?name={name}&count=10&language=en&format=json" + (apiKey.isEmpty() ? "" : "&apikey={key}"),
                apiKey.isEmpty() ? new Object[] {city} : new Object[] {city, apiKey})
            .retrieve()
            .body(GeocodingResponse.class);
        GeoPoint point = pickPlace(response, country);
        if (point != null) {
            cache.set(key, point, GEO_TTL);
        }

        return point;
    }

    /**
     * @param response Geocoding cevabı
     * @param country Ülke (API-Football adı); boşsa ilk sonuç
     * @return Koordinat; sonuç yoksa null
     */
    static GeoPoint pickPlace(GeocodingResponse response, String country) {
        if (response == null || response.results() == null || response.results().isEmpty()) {
            return null;
        }

        List<String> names = COUNTRY_ALIASES.getOrDefault(country.toLowerCase(Locale.ROOT), List.of(country.replace('-', ' ')));
        Place chosen = response.results().stream()
            .filter(place -> place.country() != null && names.stream().anyMatch(name -> name.equalsIgnoreCase(place.country())))
            .findFirst()
            .orElse(response.results().get(0));

        return chosen.latitude() == null || chosen.longitude() == null ? null : new GeoPoint(chosen.latitude(), chosen.longitude());
    }
}