package com.matchforecast.backendv2.forecasts;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;

/**
 * Yayıncı adı tek biçimde (v1'deki GeminiAbsenceResearcherTests ile aynı örnekler).
 */
class BroadcastersTest {

    @ParameterizedTest
    @CsvSource(delimiter = '|', value = {
        "tabii spor|Tabii Spor",
        "TABII SPOR 1|Tabii Spor 1",
        "beIN SPORTS 1|beIN SPORTS 1",
        "bein sports max 2|beIN SPORTS MAX 2",
        "TRT Spor Ve Bein Sports Max 1|TRT Spor, beIN SPORTS MAX 1",
        "Exxen / S Sport Plus|Exxen, S Sport Plus",
        "TV8,5|TV8,5",
        "TRT Spor, trt spor|TRT Spor",
        "TNT SPORTS|TNT Sports",
        "trt spor|TRT Spor",
        "S Sport Plus|S Sport Plus",
        "D-SMART|D-Smart",
        "TIVIBU SPOR|Tivibu Spor"})
    void nameUsesTitleCaseAndKeepsAcronyms(String raw, String expected) {
        assertThat(Broadcasters.name(raw)).isEqualTo(expected);
    }

    @ParameterizedTest
    @CsvSource(delimiter = '|', nullValues = "NULL", value = {
        "Bein Sports|beIN SPORTS",
        "TRT Spor Ve Bein Sports|TRT Spor, beIN SPORTS",
        "Bein Sports, beIN SPORTS 2|beIN SPORTS 2",
        "Bein Sports 2|beIN SPORTS 2",
        "NULL|NULL"})
    void preciseDropsBareBrandOnlyNextToANumberedChannel(String raw, String expected) {
        assertThat(Broadcasters.precise(raw)).isEqualTo(expected);
    }
}