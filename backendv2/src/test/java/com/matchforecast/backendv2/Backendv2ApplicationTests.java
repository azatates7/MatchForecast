package com.matchforecast.backendv2;

import org.junit.jupiter.api.Test;
import org.springframework.boot.test.context.SpringBootTest;

/**
 * Uygulama bağlamının (güvenlik, JWT doğrulayıcı, controller'lar) ayağa kalktığını sınar.
 * Gerçek anahtar gerekmez; test anahtarı yalnızca bu testte kullanılır.
 */
@SpringBootTest(properties = "matchforecast.jwt.secret-key=test-secret-key-that-is-at-least-32-bytes!")
class Backendv2ApplicationTests {

    @Test
    void contextLoads() {
    }
}