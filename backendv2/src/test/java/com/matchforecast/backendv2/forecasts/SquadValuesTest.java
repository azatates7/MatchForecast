package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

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
    @SuppressWarnings("unchecked")
    void applyWritesExistingRowAndAddsMissingAwayRow() {
        Map<String, Object> homeRow = new LinkedHashMap<>();
        homeRow.put("team", "Galatasaray");
        homeRow.put("last5", "WWDWL");
        Map<String, Object> absences = new LinkedHashMap<>();
        absences.put("state", "Ready");
        absences.put("form", new ArrayList<>(List.of(homeRow)));
        Map<String, Object> forecast = new LinkedHashMap<>();
        forecast.put("absences", absences);

        squadValues.apply(forecast, "Galatasaray", "Fenerbahçe");

        List<Map<String, Object>> form = (List<Map<String, Object>>) ((Map<String, Object>) forecast.get("absences")).get("form");
        assertThat(form).hasSize(2);
        assertThat(form.get(0)).containsEntry("team", "Galatasaray").containsEntry("last5", "WWDWL").containsEntry("squadValueEur", 381_500_000L);
        assertThat(form.get(1)).containsEntry("team", "Fenerbahçe").containsEntry("squadValueEur", 261_000_000L).containsKey("last5");
    }

    @Test
    void forecastWithoutAbsencesGetsUnavailableReport() {
        Map<String, Object> forecast = new LinkedHashMap<>();

        squadValues.apply(forecast, "Galatasaray", "Unknown United");

        assertThat(forecast.get("absences")).asInstanceOf(org.assertj.core.api.InstanceOfAssertFactories.MAP).containsEntry("state", "Unavailable");
    }
}