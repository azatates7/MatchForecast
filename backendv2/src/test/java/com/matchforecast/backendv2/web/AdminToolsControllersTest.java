package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.any;
import static org.mockito.ArgumentMatchers.anyString;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.time.Duration;
import java.util.List;
import java.util.Optional;

import com.matchforecast.backendv2.admin.AppSettingsAdmin;
import com.matchforecast.backendv2.admin.CacheAdmin;
import com.matchforecast.backendv2.admin.MatchInfoAdmin;
import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.models.request.admin.MatchInfoRequest;
import com.matchforecast.backendv2.models.request.admin.UpdateAppSettingRequest;
import com.matchforecast.backendv2.models.response.admin.CacheClearResponse;
import com.matchforecast.backendv2.ratelimit.RedisWindowCounter;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Uygulama ayarları, önbellek temizleme ve maç bilgileri uçları (v1'deki AppSettingsController, CacheController, MatchInfoController).
 */
class AdminToolsControllersTest {

    private final AppSettingsAdmin settings = mock(AppSettingsAdmin.class);
    private final CacheAdmin cacheAdmin = mock(CacheAdmin.class);
    private final RedisWindowCounter counter = mock(RedisWindowCounter.class);
    private final MatchInfoAdmin matchInfoAdmin = mock(MatchInfoAdmin.class);
    private final AppSettingsController appSettings = new AppSettingsController(settings);
    private final CacheController cache = new CacheController(cacheAdmin, counter, new RateLimitProperties(10, 60, false, "MatchForecast:"), 2, 60);
    private final MatchInfoController matchInfo = new MatchInfoController(matchInfoAdmin);

    private static Jwt jwt(String... permissions) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject("1").claim("unique_name", "azat").claim("role", List.of("User"))
            .claim("perm", List.of(permissions)).build();
    }

    @Test
    void cacheClearChecksPermissionBeforeTheSharedLimit() {
        assertThat(cache.clear(jwt()).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        verify(counter, never()).increment(anyString(), any());

        when(counter.increment("ratelimit:MatchForecast:cache-clear:global", Duration.ofMinutes(60)))
            .thenReturn(new RedisWindowCounter.Count(1, Duration.ofMinutes(60)), new RedisWindowCounter.Count(3, Duration.ofMinutes(40)));
        when(cacheAdmin.clear()).thenReturn(42L);

        assertThat(cache.clear(jwt("cache.clear")).getBody()).isEqualTo(new CacheClearResponse(42));
        assertThat(cache.clear(jwt("cache.clear")).getStatusCode()).isEqualTo(HttpStatus.TOO_MANY_REQUESTS);
    }

    @Test
    void cacheClearReportsUnreachableRedis() {
        when(counter.increment(anyString(), any())).thenReturn(new RedisWindowCounter.Count(1, Duration.ofMinutes(60)));
        when(cacheAdmin.clear()).thenThrow(new IllegalStateException("down"));

        assertThat(cache.clear(jwt("cache.clear")).getStatusCode()).isEqualTo(HttpStatus.SERVICE_UNAVAILABLE);
    }

    @Test
    void appSettingsNeedPermissionAndValidGuid() {
        assertThat(appSettings.getAll(null, null, jwt("cache.clear")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        assertThat(appSettings.get("not-a-guid", false, jwt("app-settings.manage")).getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
        assertThat(appSettings.update("not-a-guid", new UpdateAppSettingRequest("x", false, null), jwt("app-settings.manage"))
            .getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
        assertThat(appSettings.update("6f1c0f5e-2b8a-4a51-9d2c-1f4a8f0e9a11",
            new UpdateAppSettingRequest("x".repeat(4001), false, null), jwt("app-settings.manage")).getStatusCode())
            .isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(AppSettingsController.parse("6F1C0F5E-2B8A-4A51-9D2C-1F4A8F0E9A11")).isPresent();
    }

    @Test
    void matchInfoUsesTheUserNameAndReportsMissingMatch() {
        when(matchInfoAdmin.save(99, "trt spor", "azat")).thenReturn(Optional.empty());

        assertThat(matchInfo.getAll(jwt("users.view")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        assertThat(matchInfo.save(99, new MatchInfoRequest("trt spor"), jwt("matches.manage")).getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
        verify(matchInfoAdmin).save(99, "trt spor", "azat");
        assertThat(matchInfo.save(99, new MatchInfoRequest("x".repeat(101)), jwt("matches.manage")).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
    }
}