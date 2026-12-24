package com.matchforecast.backendv2.ai;

import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.ArgumentMatchers.isNull;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.verifyNoInteractions;
import static org.mockito.Mockito.when;

import java.math.BigDecimal;

import com.matchforecast.backendv2.config.AiProperties;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;

/**
 * Günlük sınırın, kullanım kaydının ve maliyet hesabının v1 ile aynı çalıştığını sınar.
 */
class AiCallsTest {

    private static final AiProperties PROPERTIES = new AiProperties(8000, 200, new AiProperties.Gemini(
        "https://example/v1beta/", "key", "gemini-3.1-flash-lite", "low", new BigDecimal("0.25"), new BigDecimal("1.5")));

    private final GeminiClient gemini = mock(GeminiClient.class);
    private final AiUsageStore usage = mock(AiUsageStore.class);
    private final AiCalls calls = new AiCalls(gemini, usage, PROPERTIES);

    @Test
    void dailyLimitStopsNewCallsWith429() {
        when(usage.callsToday()).thenReturn(200);

        assertThatThrownBy(() -> calls.complete(1, AiUsageStore.PURPOSE_FORECAST, "s", "u", false))
            .isInstanceOf(AiException.class)
            .satisfies(ex -> assertThat(((AiException) ex).getStatus()).isEqualTo(HttpStatus.TOO_MANY_REQUESTS));
        verifyNoInteractions(gemini);
    }

    @Test
    void successfulCallIsRecorded() {
        when(usage.callsToday()).thenReturn(10);
        AiCompletion completion = new AiCompletion("{}", 100, 50);
        when(gemini.complete("s", "u")).thenReturn(completion);

        assertThat(calls.complete(7, AiUsageStore.PURPOSE_FORECAST, "s", "u", false)).isSameAs(completion);
        verify(usage).record(eq(7), eq("Forecast"), eq(completion), isNull(), any());
    }

    @Test
    void callCanUseItsOwnThinkingLevel() {
        AiCompletion completion = new AiCompletion("{}", 100, 50);
        when(gemini.complete("s", "u", "minimal")).thenReturn(completion);
        when(gemini.complete("s", "u")).thenReturn(new AiCompletion("genel", 100, 50));

        assertThat(calls.complete(7, AiUsageStore.PURPOSE_ASK, "s", "u", true, "minimal")).isSameAs(completion);
        assertThat(calls.complete(7, AiUsageStore.PURPOSE_ASK, "s", "u", true, " ").text()).isEqualTo("genel");
    }

    @Test
    void failedCallIsRecordedWithProvidersRealStatus() {
        when(usage.callsToday()).thenReturn(10);
        when(gemini.complete("s", "u")).thenThrow(AiException.upstream("Gemini", 429));

        assertThatThrownBy(() -> calls.complete(7, AiUsageStore.PURPOSE_FORECAST, "s", "u", false)).isInstanceOf(AiException.class);
        verify(usage).record(eq(7), eq("Forecast"), isNull(), eq(429), any());
    }

    @Test
    void costUsesPricePerMillionWithSixDecimals() {
        assertThat(AiUsageStore.cost(1200, new BigDecimal("0.25"))).isEqualByComparingTo("0.000300");
        assertThat(AiUsageStore.cost(450, new BigDecimal("1.5"))).isEqualByComparingTo("0.000675");
        assertThat(AiUsageStore.cost(null, new BigDecimal("1.5"))).isEqualByComparingTo("0");
    }

    @Test
    void onlySearchesAboveTheFreeMonthlyQuotaAreBilled() {
        BigDecimal price = new BigDecimal("14");

        assertThat(AiUsageStore.searchCost(3, 100, 5000, price)).isEqualByComparingTo("0");
        assertThat(AiUsageStore.searchCost(3, 4999, 5000, price)).isEqualByComparingTo("0.028");
        assertThat(AiUsageStore.searchCost(3, 6000, 5000, price)).isEqualByComparingTo("0.042");
        assertThat(AiUsageStore.searchCost(0, 6000, 5000, price)).isEqualByComparingTo("0");
    }
}
