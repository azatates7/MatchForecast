package com.matchforecast.backendv2.ratelimit;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.time.Duration;

import com.matchforecast.backendv2.config.RateLimitProperties;
import org.junit.jupiter.api.Test;
import org.springframework.mock.web.MockFilterChain;
import org.springframework.mock.web.MockHttpServletRequest;
import org.springframework.mock.web.MockHttpServletResponse;
import tools.jackson.databind.json.JsonMapper;

/**
 * Giriş uçlarındaki hız sınırını sınar; sayaç taklit edilir, Redis gerekmez.
 */
class TokenRateLimitFilterTest {

    private static final RateLimitProperties PROPERTIES = new RateLimitProperties(10, 60, true, "MatchForecast:");

    private final RedisWindowCounter counter = mock(RedisWindowCounter.class);
    private final TokenRateLimitFilter filter = new TokenRateLimitFilter(counter, PROPERTIES, JsonMapper.builder().build());

    @Test
    void requestWithinLimitReachesController() throws Exception {
        when(counter.increment(any(), any())).thenReturn(new RedisWindowCounter.Count(10, Duration.ofSeconds(30)));
        MockFilterChain chain = new MockFilterChain();
        MockHttpServletResponse response = new MockHttpServletResponse();

        filter.doFilter(post("/api/v2/auth/token"), response, chain);

        assertThat(response.getStatus()).isEqualTo(200);
        assertThat(chain.getRequest()).isNotNull();
    }

    @Test
    void requestOverLimitGets429WithRetryAfterAndProblemDetail() throws Exception {
        when(counter.increment(any(), any())).thenReturn(new RedisWindowCounter.Count(11, Duration.ofMillis(29_200)));
        MockFilterChain chain = new MockFilterChain();
        MockHttpServletResponse response = new MockHttpServletResponse();

        filter.doFilter(post("/api/v2/auth/refresh"), response, chain);

        assertThat(response.getStatus()).isEqualTo(429);
        assertThat(response.getHeader("Retry-After")).isEqualTo("30");
        assertThat(response.getContentAsString()).contains("\"detail\":\"Çok fazla istek gönderildi. 30 saniye sonra tekrar deneyin.\"");
        assertThat(chain.getRequest()).isNull();
    }

    @Test
    void counterKeyIsSharedWithV1AndUsesCloudflareIp() throws Exception {
        MockHttpServletRequest request = post("/api/v2/auth/token");
        request.addHeader("CF-Connecting-IP", "203.0.113.7");
        when(counter.increment(eq("ratelimit:MatchForecast:token:203.0.113.7"), eq(Duration.ofSeconds(60))))
            .thenReturn(new RedisWindowCounter.Count(1, Duration.ofSeconds(60)));
        MockHttpServletResponse response = new MockHttpServletResponse();

        filter.doFilter(request, response, new MockFilterChain());

        assertThat(response.getStatus()).isEqualTo(200);
    }

    @Test
    void otherEndpointsAreNotCounted() throws Exception {
        filter.doFilter(post("/api/v2/auth/revoke"), new MockHttpServletResponse(), new MockFilterChain());
        MockHttpServletRequest get = new MockHttpServletRequest("GET", "/api/v2/me");
        filter.doFilter(get, new MockHttpServletResponse(), new MockFilterChain());

        verifyNoInteractions(counter);
    }

    /**
     * @param path Yol
     * @return POST isteği
     */
    private static MockHttpServletRequest post(String path) {
        MockHttpServletRequest request = new MockHttpServletRequest("POST", path);
        request.setRemoteAddr("10.0.0.5");

        return request;
    }
}