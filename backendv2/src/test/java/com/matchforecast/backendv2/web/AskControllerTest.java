package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.util.List;
import java.util.OptionalLong;

import com.matchforecast.backendv2.ask.AskService;
import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.models.request.AskRequest;
import com.matchforecast.backendv2.models.response.ask.AskResponse;
import com.matchforecast.backendv2.ratelimit.AiRateLimit;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.mock.web.MockHttpServletRequest;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * "Bana Sor" ucunun istek kuralları ve hız sınırı (v1'deki AskController).
 */
class AskControllerTest {

    private final AskService ask = mock(AskService.class);
    private final AiRateLimit rateLimit = mock(AiRateLimit.class);
    private final AskController controller = new AskController(ask, rateLimit, new RateLimitProperties(10, 60, true, "MatchForecast:"));
    private final MockHttpServletRequest request = new MockHttpServletRequest();
    private final Jwt jwt = Jwt.withTokenValue("t").header("alg", "HS256").subject("7").claim("role", List.of("User")).build();

    @BeforeEach
    void setUp() {
        when(rateLimit.checkAsk(any(), any())).thenReturn(OptionalLong.empty());
    }

    private ResponseEntity<?> post(String question, String team) {
        return controller.post(new AskRequest(question, null, team), jwt, request);
    }

    @Test
    void invalidRequestsReturn400() {
        for (String question : new String[] {null, "", "a", "   ", "a".repeat(301)}) {
            assertThat(post(question, null).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        }

        assertThat(post("Kim kazanır ?", "draw").getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        verifyNoInteractions(ask);
    }

    @Test
    void questionIsAnsweredWithTheGuestLeagueOfTheCountry() {
        AskResponse answer = new AskResponse("Evet.", List.of());
        when(ask.ask(any(), any(), any())).thenReturn(answer);
        request.addHeader("CF-IPCountry", "DE");

        ResponseEntity<?> response = post("Kim kazanır ?", "home");

        assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
        assertThat(response.getBody()).isEqualTo(answer);
        verify(ask).ask(eq(new AskRequest("Kim kazanır ?", null, "home")), eq(jwt), eq(new GuestLeague("Germany", "Bundesliga")));
    }

    @Test
    void tooManyQuestionsReturn429WithRetryAfter() {
        when(rateLimit.checkAsk(any(), any())).thenReturn(OptionalLong.of(90));

        ResponseEntity<?> response = post("Kim kazanır ?", null);

        assertThat(response.getStatusCode()).isEqualTo(HttpStatus.TOO_MANY_REQUESTS);
        assertThat(response.getHeaders().getFirst("Retry-After")).isEqualTo("90");
        verifyNoInteractions(ask);
    }
}
