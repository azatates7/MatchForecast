package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.tuple;

import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Kadro değeri dosyasının okunmasını ve v1'deki eşleştirme / ekleme kuralını sınar.
 */
class SquadValuesTest {

    private final SquadValues squadValues = new SquadValues(JsonMapper.builder().build());

    @Test
    void normalizeIgnoresCaseAccentsSuffixesAndYears() {
        assertThat(SquadValues.normalize("Fenerbahçe")).isEqualTo("fenerbahce");
        assertThat(SquadValues.normalize("1. FC Köln")).isEqualTo("koln");
        assertThat(SquadValues.normalize("İstanbul Başakşehir")).isEqualTo("istanbul basaksehir");
        assertThat(SquadValues.normalize("Borussia Dortmund 09")).isEqualTo("borussia dortmund");
    }

    @Test
    void findsTeamsFromBundledFile() {
        assertThat(squadValues.count()).isGreaterThan(100);
        assertThat(squadValues.find("Galatasaray")).isEqualTo(381_500_000L);
        assertThat(squadValues.find("FENERBAHCE")).isEqualTo(261_000_000L);
        assertThat(squadValues.find("Unknown United")).isNull();
    }

    @Test
    void applyWritesExistingRowAndAddsMissingAwayRow() {
        ForecastResult forecast = squadValues.apply(ForecastSamples.read("""
            {"absences":{"state":"Ready","form":[{"team":"Galatasaray","last5":"WWDWL"}]}}
            """), "Galatasaray", "Fenerbahçe");

        assertThat(forecast.absences().form()).extracting(TeamForm::team, TeamForm::last5, TeamForm::squadValueEur)
            .containsExactly(tuple("Galatasaray", "WWDWL", 381_500_000L), tuple("Fenerbahçe", null, 261_000_000L));
    }

    @Test
    void forecastWithoutAbsencesGetsUnavailableReport() {
        ForecastResult forecast = squadValues.apply(ForecastSamples.read("{}"), "Galatasaray", "Unknown United");

        assertThat(forecast.absences().state()).isEqualTo("Unavailable");
    }
}
