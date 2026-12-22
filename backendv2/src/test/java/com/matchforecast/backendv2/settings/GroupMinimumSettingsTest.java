package com.matchforecast.backendv2.settings;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.HashMap;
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
        Map<String, Object> settings = new HashMap<>(SharedSettingsInitializer.groupMinimums(
            Map.of("Forecast__GroupMinProbability__BothTeamsScore", "60", "Forecast__PredictionCount", "10")));
        // Yarı ömür 0 olamaz; uygulamada varsayılanı application.yml verir.
        settings.put("matchforecast.forecast.goal-baseline-half-life-days", 240);

        assertThat(new Binder(new MapConfigurationPropertySource(settings)).bind("matchforecast.forecast", ForecastProperties.class).get()
            .groupMinProbability()).isEqualTo(Map.of("BothTeamsScore", 60));
    }
}
