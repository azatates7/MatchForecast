package com.matchforecast.backendv2.config;

import static org.springframework.security.test.web.servlet.request.SecurityMockMvcRequestPostProcessors.jwt;
import static org.springframework.security.test.web.servlet.setup.SecurityMockMvcConfigurers.springSecurity;
import static org.springframework.test.web.servlet.request.MockMvcRequestBuilders.get;
import static org.springframework.test.web.servlet.result.MockMvcResultMatchers.status;

import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.test.web.servlet.MockMvc;
import org.springframework.test.web.servlet.setup.MockMvcBuilders;
import org.springframework.web.context.WebApplicationContext;

/**
 * Yönetim uçları varsayılan kapalı: Admin token'ı da 403 alır, görüntüleme uçları etkilenmez.
 */
@SpringBootTest(properties = "matchforecast.jwt.secret-key=test-secret-key-that-is-at-least-32-bytes!")
class AdminSwitchTest {

    @Autowired
    private WebApplicationContext context;

    private MockMvc mvc;

    @BeforeEach
    void setUp() {
        mvc = MockMvcBuilders.webAppContextSetup(context).apply(springSecurity()).build();
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "/api/v2/admin/jobs/daily-forecasts", "/api/v2/admin/kafka/dlq", "/api/v2/admin/match-info", "/api/v2/admin/links/transfermarkt",
        "/api/v2/users", "/api/v2/users/1", "/api/v2/roles", "/api/v2/groups", "/api/v2/permissions", "/api/v2/app-settings",
        "/api/v2/ai-usage", "/api/v2/cache", "/api/v2/accuracy"
    })
    void adminPathsAreClosed(String path) throws Exception {
        mvc.perform(get(path).with(jwt().jwt(token -> token.subject("1").claim("role", "Admin")))).andExpect(status().isForbidden());
    }

    @Test
    void viewingPathsStayOpen() throws Exception {
        mvc.perform(get("/api/v2/password")).andExpect(status().isOk());
        mvc.perform(get("/api/v2/push/public-key").with(jwt().jwt(token -> token.subject("1")))).andExpect(status().is2xxSuccessful());
    }
}
