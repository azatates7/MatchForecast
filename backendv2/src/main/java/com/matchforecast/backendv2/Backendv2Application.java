package com.matchforecast.backendv2;

import org.springframework.boot.SpringApplication;
import org.springframework.boot.autoconfigure.SpringBootApplication;
import org.springframework.boot.context.properties.ConfigurationPropertiesScan;

/**
 * MatchForecast v2 API giriş noktası.
 * Ayar sınıfları (@ConfigurationProperties) bu paketin altında otomatik bulunur.
 */
@SpringBootApplication
@ConfigurationPropertiesScan
public class Backendv2Application {

    /**
     * Uygulamayı başlatır.
     *
     * @param args Komut satırı argümanları
     */
    public static void main(String[] args) {
        SpringApplication.run(Backendv2Application.class, args);
    }
}