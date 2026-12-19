package com.matchforecast.backendv2.account;

import static org.assertj.core.api.Assertions.assertThat;

import org.junit.jupiter.api.Test;

/**
 * Refresh token hash'i v1'deki Hash() ile aynı olmalı (SHA-256, küçük harf hex); aksi halde v1'de alınan token v2'de bulunamaz.
 */
class RefreshTokenHashTest {

    @Test
    void matchesV1Hash() {
        assertThat(AuthService.hash("abc-refresh")).isEqualTo("b52afe8ddf164af2c0b134dd25dc7cda90874b01ca337a01e7b0fa25d68885b5");
    }
}