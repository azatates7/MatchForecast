package com.matchforecast.backendv2.referees;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/**
 * Wikidata cevabından hakem fotoğrafı.
 */
class RefereePhotosTest {

    @Test
    void recognisesRefereeDescriptions() {
        assertThat(RefereePhotos.isReferee("Turkish football Referee")).isTrue();
        assertThat(RefereePhotos.isReferee("Türk futbol hakemi")).isTrue();
        assertThat(RefereePhotos.isReferee("Turkish footballer")).isFalse();
    }

    @Test
    void readsTheFirstImage() {
        String body = """
            {"entities":{"Q1":{"claims":{"P18":[{"mainsnak":{"snaktype":"novalue"}},
              {"mainsnak":{"datavalue":{"value":"Halil Umut Meler (2019).jpg"}}}]}}}}
            """;
        RefereePhotos.Photo photo = RefereePhotos.image(JsonMapper.builder().build().readTree(body), "Q1");

        assertThat(photo.url()).isEqualTo("https://commons.wikimedia.org/wiki/Special:FilePath/Halil_Umut_Meler_%282019%29.jpg?width=160");
        assertThat(photo.sourcePage()).isEqualTo("https://commons.wikimedia.org/wiki/File:Halil_Umut_Meler_%282019%29.jpg");
        assertThat(RefereePhotos.image(JsonMapper.builder().build().readTree("{}"), "Q1")).isNull();
    }
}
