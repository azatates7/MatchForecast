package com.matchforecast.backendv2;

import org.junit.jupiter.api.Test;
import org.springframework.boot.test.context.SpringBootTest;

/**
 * Uygulama bağlamının (güvenlik, JWT, JPA, controller'lar) ayağa kalktığını sınar.
 * Supabase yerine bellekte H2 kullanılır (test bağımlılığı); tablo oluşturulmaz (ddl-auto: none), sorgu çalıştırılmaz.
 * Redis bağlantısı ilk kullanımda açıldığı için Redis gerekmez.
 */
@SpringBootTest(properties = "matchforecast.jwt.secret-key=test-secret-key-that-is-at-least-32-bytes!")
class Backendv2ApplicationTests {

    @Test
    void contextLoads() {
    }
}