package com.matchforecast.backendv2.geo;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.within;

import java.util.List;

import org.junit.jupiter.api.Test;

/**
 * Şehirler arası mesafe: kuş uçuşu formül ve aynı adlı şehirlerde ülke seçimi (v1 ile aynı).
 */
class CityDistancesTest {

    @Test
    void haversineDistanceIstanbulAnkara() {
        assertThat(CityDistances.haversineKm(41.0082, 28.9784, 39.9334, 32.8597)).isCloseTo(350.0, within(5.0));
        assertThat(CityDistances.haversineKm(41.0, 29.0, 41.0, 29.0)).isZero();
    }

    @Test
    void placeOfTheMatchingCountryIsPreferred() {
        CityDistances.GeocodingResponse response = new CityDistances.GeocodingResponse(List.of(
            new CityDistances.Place(42.99, -71.46, "United States"),
            new CityDistances.Place(53.48, -2.24, "United Kingdom")));

        assertThat(CityDistances.pickPlace(response, "England")).isEqualTo(new CityDistances.GeoPoint(53.48, -2.24));
        assertThat(CityDistances.pickPlace(response, "")).isEqualTo(new CityDistances.GeoPoint(42.99, -71.46));
        assertThat(CityDistances.pickPlace(new CityDistances.GeocodingResponse(null), "England")).isNull();
    }
}