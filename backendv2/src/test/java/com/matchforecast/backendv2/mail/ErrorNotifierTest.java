package com.matchforecast.backendv2.mail;

import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.ArgumentMatchers.contains;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.times;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Clock;
import java.time.Instant;
import java.util.List;

import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.mock.env.MockEnvironment;

/**
 * Hata e-postası: aynı hata süre dolmadan yinelenmez, farklı hata sayısı sınırlıdır.
 */
class ErrorNotifierTest {

    private static final Instant NOW = Instant.parse("2026-12-22T21:00:00Z");

    private final MailService mail = mock(MailService.class);
    private final Clock clock = mock(Clock.class);

    @BeforeEach
    void setUp() {
        when(clock.instant()).thenReturn(NOW);
    }

    private ErrorNotifier notifier(boolean enabled, String admin) {
        return new ErrorNotifier(mail, clock, 10, enabled, new MockEnvironment()
            .withProperty("ASPNETCORE_ENVIRONMENT", "Production").withProperty("Smtp__AdminEmails__0", admin));
    }

    private static void fail(ErrorNotifier notifier, String path, String message) {
        notifier.notify("GET", path, "refresh=true", 502, new IllegalStateException(message));
    }

    @Test
    void sameErrorIsSentOncePerWindow() {
        ErrorNotifier notifier = notifier(true, "admin@example.com");

        fail(notifier, "/api/v2/matches/1/forecast", "Gemini 503");
        fail(notifier, "/api/v2/matches/2/forecast", "Gemini 503");
        verify(mail).sendTextInBackground(eq(List.of("admin@example.com")), eq("[MatchForecast][Production] HTTP 502 - GET /api/v2/matches/1/forecast"),
            contains("/api/v2/matches/1/forecast?refresh=true"), anyString());

        when(clock.instant()).thenReturn(NOW.plusSeconds(600));
        fail(notifier, "/api/v2/matches/2/forecast", "Gemini 503");
        verify(mail, times(2)).sendTextInBackground(any(), anyString(), anyString(), anyString());
    }

    @Test
    void numberOfDifferentErrorsIsLimited() {
        ErrorNotifier notifier = notifier(true, "admin@example.com");
        for (int i = 0; i < ErrorNotifier.MAX_ERRORS + 5; i++) {
            fail(notifier, "/api/v2/matches", "error " + i);
        }

        verify(mail, times(ErrorNotifier.MAX_ERRORS)).sendTextInBackground(any(), anyString(), anyString(), anyString());
    }

    @Test
    void nothingIsSentWhenDisabledOrWithoutAdmin() {
        fail(notifier(false, "admin@example.com"), "/api/v2/matches", "x");
        fail(notifier(true, ""), "/api/v2/matches", "x");

        verify(mail, never()).sendTextInBackground(any(), anyString(), anyString(), anyString());
    }
}
