package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.api.Test;

/**
 * Yanlış yazılmış kulüp adlarının düzeltilmesi (v1'deki TeamNames testleriyle aynı örnekler).
 */
class TeamNamesTest {

    @Test
    void fixesPlainAndEscapedSpelling() {
        assertThat(TeamNames.fix("Galatasaray – Muş Sport Klübü")).isEqualTo("Galatasaray – Muş Spor Kulübü");
        assertThat(TeamNames.fix("{\"name\":\"Mu\\u015f Sport Kl\\u00fcb\\u00fc\"}")).isEqualTo("{\"name\":\"Mu\\u015F Spor Kul\\u00FCb\\u00FC\"}");
        assertThat(TeamNames.fix("Galatasaray")).isEqualTo("Galatasaray");
        assertThat(TeamNames.fix(null)).isNull();
    }

    @Test
    void variantsIncludeTheOldSpelling() {
        assertThat(TeamNames.variants("Muş Spor Kulübü")).containsExactly("Muş Spor Kulübü", "Muş Sport Klübü");
        assertThat(TeamNames.variants("Galatasaray")).containsExactly("Galatasaray");
    }
}
