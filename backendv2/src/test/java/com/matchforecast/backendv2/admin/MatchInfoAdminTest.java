package com.matchforecast.backendv2.admin;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.api.Test;

/**
 * Elle girilen yayıncı adı tek biçimde saklanır (v1'deki MatchInfoController.Normalize).
 */
class MatchInfoAdminTest {

    @Test
    void broadcastIsNormalizedAndBlankMeansNoOverride() {
        assertThat(MatchInfoAdmin.normalize("  tabii spor 1 ")).isEqualTo("Tabii Spor 1");
        assertThat(MatchInfoAdmin.normalize("bein sports max 2 ve trt spor")).isEqualTo("beIN SPORTS MAX 2, TRT Spor");
        assertThat(MatchInfoAdmin.normalize("   ")).isNull();
        assertThat(MatchInfoAdmin.normalize(null)).isNull();
    }
}