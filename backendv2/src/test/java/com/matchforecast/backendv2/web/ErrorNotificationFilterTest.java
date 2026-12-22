package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.get;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.status;

import java.io.IOException;

import com.matchforecast.backendv2.mail.ErrorNotifier;
import org.junit.jupiter.api.Test;
import org.springframework.boot.webmvc.error.DefaultErrorAttributes;
import org.springframework.http.ResponseEntity;
import org.springframework.mock.web.MockHttpServletRequest;
import org.springframework.mock.web.MockHttpServletResponse;
import org.springframework.test.web.servlet.MockMvc;
import org.springframework.test.web.servlet.setup.MockMvcBuilders;
import org.springframework.web.bind.annotation.ExceptionHandler;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RestController;
import org.springframework.web.servlet.mvc.method.annotation.ExceptionHandlerExceptionResolver;

/**
 * Hangi hataların yöneticiye bildirildiği.
 */
class ErrorNotificationFilterTest {

    private final ErrorNotifier notifier = mock(ErrorNotifier.class);
    private final DefaultErrorAttributes errors = new DefaultErrorAttributes();
    private final ErrorNotificationFilter filter = new ErrorNotificationFilter(notifier, errors);

    @RestController
    static class FailingController {

        @GetMapping("/bad-gateway")
        String badGateway() {
            throw new IllegalStateException("AI");
        }

        @GetMapping("/bad-request")
        String badRequest() {
            throw new IllegalArgumentException("input");
        }

        @GetMapping("/unavailable")
        ResponseEntity<Void> unavailable() {
            return ResponseEntity.status(503).build();
        }

        @ExceptionHandler(IllegalStateException.class)
        ResponseEntity<Void> onState() {
            return ResponseEntity.status(502).build();
        }

        @ExceptionHandler(IllegalArgumentException.class)
        ResponseEntity<Void> onArgument() {
            return ResponseEntity.status(400).build();
        }
    }

    private void verifyNothingIsReported() {
        verify(notifier, never()).notify(any(), any(), any(), anyInt(), any());
    }

    // Controller'ın yanıta çevirdiği hata, uygulamadaki gibi DefaultErrorAttributes üzerinden bulunur.
    @Test
    void onlyServerErrorsWithAnExceptionAreReported() throws Exception {
        MockMvc mvc = MockMvcBuilders.standaloneSetup(new FailingController()).addFilters(filter)
            .setHandlerExceptionResolvers(errors, handlers()).build();

        mvc.perform(get("/bad-request")).andExpect(status().isBadRequest());
        mvc.perform(get("/unavailable")).andExpect(status().isServiceUnavailable());
        verifyNothingIsReported();

        mvc.perform(get("/bad-gateway")).andExpect(status().isBadGateway());
        verify(notifier).notify(eq("GET"), eq("/bad-gateway"), any(), eq(502), any(IllegalStateException.class));
    }

    @Test
    void unhandledErrorIsReportedAndRethrown() {
        IllegalStateException error = new IllegalStateException("x");

        assertThatThrownBy(() -> filter.doFilter(new MockHttpServletRequest("GET", "/api/v2/matches"), new MockHttpServletResponse(), (request, response) -> {
            throw error;
        })).isSameAs(error);

        verify(notifier).notify("GET", "/api/v2/matches", null, 500, error);
    }

    @Test
    void closedConnectionIsNotAnError() {
        assertThatThrownBy(() -> filter.doFilter(new MockHttpServletRequest("GET", "/api/v2/matches"), new MockHttpServletResponse(), (request, response) -> {
            throw new IOException("Broken pipe");
        })).isInstanceOf(IOException.class);

        verifyNothingIsReported();
    }

    private static ExceptionHandlerExceptionResolver handlers() {
        ExceptionHandlerExceptionResolver resolver = new ExceptionHandlerExceptionResolver();
        resolver.afterPropertiesSet();

        return resolver;
    }
}
