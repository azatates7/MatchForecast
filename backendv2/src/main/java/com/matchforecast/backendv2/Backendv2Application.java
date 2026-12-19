package com.matchforecast.backendv2;

import com.matchforecast.backendv2.settings.SharedSettingsInitializer;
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
     * Uygulamayı başlatır; v1 ile ortak ayarlar (app_settings) bean'lerden önce yüklenir.
     *
     * @param args Komut satırı argümanları
     */
    public static void main(String[] args) {
        SpringApplication application = new SpringApplication(Backendv2Application.class);
        application.addInitializers(new SharedSettingsInitializer());
        application.run(args);
    }
}