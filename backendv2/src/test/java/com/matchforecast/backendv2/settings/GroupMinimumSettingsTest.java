package com.matchforecast.backendv2.settings;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.Map;

import com.matchforecast.backendv2.config.ForecastProperties;
import org.junit.jupiter.api.Test;
import org.springframework.boot.context.properties.bind.Binder;
import org.springframework.boot.context.properties.source.MapConfigurationPropertySource;

/**
 * V1'in Forecast:GroupMinProbability:{Grup} ayarlarının tahmin ayarlarına bağlanması.
 */
class GroupMinimumSettingsTest {

    @Test
    void groupMinimumsAreBoundWithTheirOriginalNames() {
        Map<String, Object> settings = SharedSettingsInitializer.groupMinimums(
            Map.of("Forecast__GroupMinProbability__BothTeamsScore", "60", "Forecast__PredictionCount", "10"));

        assertThat(new Binder(new MapConfigurationPropertySource(settings)).bind("matchforecast.forecast", ForecastProperties.class).get()
            .groupMinProbability()).isEqualTo(Map.of("BothTeamsScore", 60));
    }
}
