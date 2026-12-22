package com.matchforecast.backendv2.weather;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Instant;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.List;
import java.util.Optional;

import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.WeatherProperties;
import com.matchforecast.backendv2.geo.CityDistances;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.MatchWeather;
import com.matchforecast.backendv2.weather.OpenMeteoWeather.ForecastResponse;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Open-Meteo cevabının okunması ve zorlu koşullar; örnekler v1 testlerinden.
 */
class OpenMeteoWeatherTest {

    private static final WeatherProperties PROPERTIES = new WeatherProperties(true, "https://example.test/forecast", "", 4, 40, 60, 32, -5);
    private static final JsonMapper JSON = JsonMapper.builder().build();
    private static final Instant NOW = Instant.parse("2026-12-20T09:00:00Z");

    private final CityDistances cities = mock(CityDistances.class);
    private final V2Cache cache = mock(V2Cache.class);
    private final OpenMeteoWeather weather = new OpenMeteoWeather(cities, cache, PROPERTIES, Clock.fixed(NOW, ZoneOffset.UTC));

    private static MatchSummary match(String city, int daysAhead) {
        return new MatchSummary(5, OffsetDateTime.ofInstant(NOW, ZoneOffset.UTC).plusDays(daysAhead), "Süper Lig", "Turkey", "A", "B", "NS", null, null,
            null, null, null, 1, 2, null, null, null, city, null, 203, 2026, null);
    }

    private static MatchWeather parse(String json) {
        return OpenMeteoWeather.parse(JSON.readValue(json, ForecastResponse.class), "Istanbul", PROPERTIES);
    }

    private static List<String> conditions(double temperature, double rain, double snow, double wind, int wmo) {
        return OpenMeteoWeather.conditions(temperature, rain, snow, wind, null, wmo, PROPERTIES);
    }

    @Test
    void kickoffHourIsReadAndSevereConditionsAreFlagged() {
        MatchWeather result = parse("""
            {"hourly": {"time": ["2026-12-02T19:00"], "temperature_2m": [6.24], "precipitation": [5.2], "snowfall": [0],
                        "weather_code": [63], "wind_speed_10m": [28.4], "wind_gusts_10m": [61]}}
            """);

        assertThat(result).isEqualTo(new MatchWeather("Istanbul", 6.2, 5.2, 28, 61.0, 63, List.of(MatchWeather.HEAVY_RAIN, MatchWeather.WIND)));
        String json = JSON.writeValueAsString(result);
        assertThat(json).contains("\"severe\":true", "\"windGusts\":61.0");
        // Önbellekten okunurken hesaplanan alan yok sayılır.
        assertThat(JSON.readValue(json, MatchWeather.class)).isEqualTo(result);
    }

    @Test
    void missingHourGivesNull() {
        assertThat(parse("{\"hourly\": {\"temperature_2m\": []}}")).isNull();
        assertThat(parse("{}")).isNull();
    }

    @Test
    void conditionsFollowThresholds() {
        assertThat(conditions(15, 0.5, 0, 10, 61)).isEmpty();
        assertThat(conditions(-1, 1, 0.7, 10, 73)).containsExactly(MatchWeather.SNOW);
        assertThat(conditions(20, 2, 0, 15, 95)).containsExactly(MatchWeather.STORM);
        assertThat(conditions(34, 0, 0, 10, 0)).containsExactly(MatchWeather.HEAT);
        assertThat(conditions(-7, 0, 0, 42, 3)).containsExactly(MatchWeather.WIND, MatchWeather.COLD);
    }

    @Test
    void unknownCityFarMatchAndErrorsGiveNull() {
        assertThat(weather.get(match(null, 1))).isNull();
        assertThat(weather.get(match("Istanbul", 16))).isNull();
        verifyNoInteractions(cities, cache);

        when(cache.get(anyString(), any())).thenReturn(Optional.empty());
        when(cities.geocode("Istanbul", "Turkey")).thenThrow(new IllegalStateException("down"));
        assertThat(weather.get(match("Istanbul", 1))).isNull();
    }
}
