package com.matchforecast.backendv2.matches;

import static org.assertj.core.api.Assertions.assertThat;

import java.nio.charset.StandardCharsets;

import org.junit.jupiter.api.Test;

/**
 * İstek kaydı: v1'deki ApiFootballRequestLog.ErrorsOf ile aynı hata ayıklama.
 */
class ApiFootballRequestLogTest {

    @Test
    void errorsOfIgnoresEmptyErrors() {
        assertThat(ApiFootballRequestLog.errorsOf(bytes("{\"get\":\"fixtures\",\"errors\":[],\"response\":[]}"))).isNull();
        assertThat(ApiFootballRequestLog.errorsOf(bytes("{\"errors\": {},\"response\":[]}"))).isNull();
        assertThat(ApiFootballRequestLog.errorsOf(bytes("{\"response\":[]}"))).isNull();
    }

    @Test
    void errorsOfReturnsErrorObject() {
        assertThat(ApiFootballRequestLog.errorsOf(bytes("{\"errors\":{\"requests\":\"You have reached the request limit for the day\"},\"response\":[]}")))
            .isEqualTo("{\"requests\":\"You have reached the request limit for the day\"}");
    }

    @Test
    void errorsOfIsCappedAt300Characters() {
        String body = "{\"errors\":{\"token\":\"" + "x".repeat(500) + "\"}}";

        assertThat(ApiFootballRequestLog.errorsOf(bytes(body))).hasSize(300);
    }

    private static byte[] bytes(String text) {
        return text.getBytes(StandardCharsets.UTF_8);
    }
}