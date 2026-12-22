package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;

import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Kayıtlı tahminin tipli okunması: hiçbir alan kaybolmaz, eski kayıtlar da açılır.
 */
class ForecastJsonTest {

    private final JsonMapper json = JsonMapper.builder().build();
    private final ForecastJson forecastJson = new ForecastJson(json);

    @Test
    void fullRecordIsWrittenBackWithoutLosingAnyField() {
        String text = ForecastSamples.text(ForecastSamples.FULL).replace("00.1234567+03:00", "00+03:00");

        // Saatler +03:00 kalır; UTC'ye çevrilseydi metinler farklı olurdu.
        assertThat(json.readTree(json.writeValueAsString(ForecastSamples.read(text)))).isEqualTo(json.readTree(text));
    }

    @Test
    void oldRecordWithoutLaterFieldsIsStillReadable() {
        ForecastResult old = ForecastSamples.read(ForecastSamples.text(ForecastSamples.OLD));

        assertThat(old.outcomes().home()).isEqualTo(48);
        assertThat(old.outcomes().bttsYes()).isZero();
        assertThat(old.lineupsAfterForecast()).isFalse();
        assertThat(old.market()).isNull();
        assertThat(old.absences().form()).singleElement().extracting(TeamForm::last5).isEqualTo("WWDWL");
    }

    @Test
    void unknownMetricIsEmptyAndBrokenJsonIsNotAForecast() {
        assertThat(ForecastSamples.read("{\"stats\":[{\"metric\":\"Offsides\",\"expected\":3}]}").stats()).singleElement()
            .satisfies(stat -> assertThat(stat.metric()).isNull());
        assertThat(forecastJson.read("not json", 7)).isEmpty();
        assertThat(forecastJson.read("null", 7)).isEmpty();
    }
}
