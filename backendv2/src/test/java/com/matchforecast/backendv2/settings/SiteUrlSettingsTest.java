package com.matchforecast.backendv2.settings;

import static org.assertj.core.api.Assertions.assertThat;

import java.io.IOException;
import java.util.Map;

import org.junit.jupiter.api.Test;
import org.springframework.boot.env.YamlPropertySourceLoader;
import org.springframework.core.env.MapPropertySource;
import org.springframework.core.env.StandardEnvironment;
import org.springframework.core.io.ClassPathResource;

/**
 * V2'nin e-postalarındaki site adresi (application.yml): SITE_URL_V2, yoksa v1 ile ortak adres.
 */
class SiteUrlSettingsTest {

    private static final String SHARED = "https://example.com/";
    private static final String REACT = "https://v2.example.com/";

    @Test
    void reactAddressIsUsedWhenSet() throws IOException {
        assertThat(siteUrl(Map.of("Auth__PasswordResetUrl", SHARED, "SITE_URL_V2", REACT))).isEqualTo(REACT);
    }

    @Test
    void sharedAddressIsUsedOtherwise() throws IOException {
        assertThat(siteUrl(Map.of("Auth__PasswordResetUrl", SHARED))).isEqualTo(SHARED);
    }

    private static String siteUrl(Map<String, Object> settings) throws IOException {
        StandardEnvironment environment = new StandardEnvironment();
        environment.getPropertySources().addFirst(new MapPropertySource("settings", settings));
        new YamlPropertySourceLoader().load("application", new ClassPathResource("application.yml")).forEach(environment.getPropertySources()::addLast);

        return environment.getProperty("matchforecast.auth.password-reset-url");
    }
}
