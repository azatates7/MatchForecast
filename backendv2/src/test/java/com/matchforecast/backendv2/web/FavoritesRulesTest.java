package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.api.Test;

/**
 * Favori lig anahtarı: boş olamaz, kırpıldıktan sonra en fazla 200 karakter (v1 ile aynı).
 */
class FavoritesRulesTest {

    @Test
    void leagueKeyRules() {
        assertThat(FavoritesController.validLeague("Turkey / Süper Lig")).isTrue();
        assertThat(FavoritesController.validLeague("  " + "x".repeat(200) + "  ")).isTrue();
        assertThat(FavoritesController.validLeague("x".repeat(201))).isFalse();
        assertThat(FavoritesController.validLeague("   ")).isFalse();
        assertThat(FavoritesController.validLeague(null)).isFalse();
    }
}