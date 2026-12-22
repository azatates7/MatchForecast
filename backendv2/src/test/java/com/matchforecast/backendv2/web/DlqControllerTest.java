package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.Mockito.doThrow;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.util.List;

import com.matchforecast.backendv2.messaging.DlqAdmin;
import com.matchforecast.backendv2.models.response.admin.DlqPurgeResponse;
import org.junit.jupiter.api.Test;
import org.springframework.amqp.AmqpConnectException;
import org.springframework.http.HttpStatus;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * DLQ uçlarının yetki ve hata kodları (v1'deki KafkaDlqController).
 */
class DlqControllerTest {

    private final DlqAdmin dlq = mock(DlqAdmin.class);
    private final DlqController controller = new DlqController(dlq);

    private static Jwt jwt(String... permissions) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject("1").claim("role", List.of("User")).claim("perm", List.of(permissions)).build();
    }

    @Test
    void needsKafkaManageAndMapsErrors() {
        assertThat(controller.purge(jwt("users.manage")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        verify(dlq, never()).purge();

        when(dlq.purge()).thenReturn(3);
        assertThat(controller.purge(jwt("kafka.manage")).getBody()).isEqualTo(new DlqPurgeResponse(3));

        when(dlq.replayAll()).thenThrow(new AmqpConnectException(new RuntimeException("down")));
        assertThat(controller.replayAll(jwt("kafka.manage")).getStatusCode()).isEqualTo(HttpStatus.SERVICE_UNAVAILABLE);
    }

    @Test
    void dismissReturnsNoContentOrNotFound() {
        assertThat(controller.dismiss(0, 1001, jwt("kafka.manage")).getStatusCode()).isEqualTo(HttpStatus.NO_CONTENT);

        doThrow(new DlqAdmin.DlqException(HttpStatus.NOT_FOUND, "Kayıt bulunamadı.")).when(dlq).dismiss(9);
        assertThat(controller.dismiss(0, 9, jwt("kafka.manage")).getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
    }
}