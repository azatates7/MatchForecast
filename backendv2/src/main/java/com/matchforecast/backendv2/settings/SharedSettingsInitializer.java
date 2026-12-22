package com.matchforecast.backendv2.settings;

import java.sql.Connection;
import java.sql.DriverManager;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.util.LinkedHashMap;
import java.util.Map;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.context.ApplicationContextInitializer;
import org.springframework.context.ConfigurableApplicationContext;
import org.springframework.core.env.ConfigurableEnvironment;
import org.springframework.core.env.MapPropertySource;

/**
 * V1 ile ortak ayarları, bean'ler oluşmadan önce ortama ekler.
 * Ortamdan yalnızca v1'deki iki değer okunur: ConnectionStrings__Supabase ve AppSettings__EncryptionKey.
 * Diğer her şey (Jwt, Smtp, Redis, Auth...) v1'in app_settings satırlarından gelir; anahtarlar "Jwt:SecretKey" => "Jwt__SecretKey" biçimine çevrilir, böylece application.yml'deki ${Jwt__SecretKey} hem ortamdan hem DB'den okunur.
 * V1'deki gibi DB değerleri ortam değişkenlerini ezer.
 * Redis__ConnectionString (StackExchange biçimi) spring.data.redis.* ayarlarına çevrilir.
 * Bağlantı dizesi yoksa (testler) DB'ye gidilmez.
 */
public final class SharedSettingsInitializer implements ApplicationContextInitializer<ConfigurableApplicationContext> {

    /**
     * V1'in ayar satırları; v2 aynı satırları okur, kendi satırı yoktur.
     */
    public static final String TARGET_PROJECT = "MatchForecast.Api";
    public static final String PROPERTY_SOURCE_NAME = "matchforecastSharedSettings";
    private static final String GROUP_MINIMUM_PREFIX = "Forecast__GroupMinProbability__";

    private static final Log LOG = LogFactory.getLog(SharedSettingsInitializer.class);

    /**
     * Ayarları okuyup en yüksek öncelikle ortama ekler.
     *
     * @param context Henüz bean'leri oluşmamış uygulama bağlamı
     */
    @Override
    public void initialize(ConfigurableApplicationContext context) {
        ConfigurableEnvironment environment = context.getEnvironment();
        Map<String, Object> properties = new LinkedHashMap<>();

        String connectionString = environment.getProperty("ConnectionStrings__Supabase", "");
        if (connectionString.isBlank()) {
            LOG.warn("ConnectionStrings__Supabase is empty; shared settings are not loaded from the database.");
        } else {
            properties.putAll(loadFromDatabase(environment, connectionString));
        }

        // Redis bağlantısı v1'deki gibi önce DB'den, yoksa ortamdan (Redis__ConnectionString).
        Object redis = properties.getOrDefault("Redis__ConnectionString", environment.getProperty("Redis__ConnectionString", ""));
        if (!redis.toString().isBlank()) {
            properties.putAll(V1ConnectionStrings.toRedisProperties(redis.toString()));
        }

        // Tahmin grubu adları önceden bilinmediği için application.yml'de tek tek yazılamaz; ortam değişkenleri ve DB'deki anahtarlar tabloya çevrilir (DB öncelikli).
        Map<String, Object> groupMinimums = groupMinimums(environment.getSystemEnvironment());
        groupMinimums.putAll(groupMinimums(properties));
        properties.putAll(groupMinimums);

        if (!properties.isEmpty()) {
            environment.getPropertySources().addFirst(new MapPropertySource(PROPERTY_SOURCE_NAME, properties));
        }
    }

    /**
     * V1'deki Forecast:GroupMinProbability:{Grup} ayarları.
     *
     * @param settings Ayarlar ("Forecast__GroupMinProbability__Grup" => değer)
     * @return ForecastProperties.groupMinProbability'ye bağlanan ayarlar
     */
    static Map<String, Object> groupMinimums(Map<String, Object> settings) {
        Map<String, Object> result = new LinkedHashMap<>();
        settings.forEach((key, value) -> {
            if (key.startsWith(GROUP_MINIMUM_PREFIX)) {
                result.put("matchforecast.forecast.group-min-probability[" + key.substring(GROUP_MINIMUM_PREFIX.length()) + "]", value);
            }
        });

        return result;
    }

    /**
     * Datasource ayarlarını ve v1'in app_settings satırlarını okur.
     *
     * @param environment Spring ortamı
     * @param connectionString V1'in Npgsql bağlantı dizesi
     * @return Ortama eklenecek ayarlar
     */
    private static Map<String, Object> loadFromDatabase(ConfigurableEnvironment environment, String connectionString) {
        String encryptionKey = environment.getProperty("AppSettings__EncryptionKey", "");
        if (encryptionKey.isBlank()) {
            throw new IllegalStateException("AppSettings__EncryptionKey is not set; it must be the same key v1 uses.");
        }

        // V1'de ASPNETCORE_ENVIRONMENT; yerelde yanlışlıkla Production satırları okunmasın diye varsayılan Development.
        String settingsEnvironment = environment.getProperty("ASPNETCORE_ENVIRONMENT", "Development");

        Map<String, Object> properties = new LinkedHashMap<>(V1ConnectionStrings.toDataSourceProperties(connectionString));
        Map<String, String> settings = loadSettings(properties, settingsEnvironment, new AppSettingsCrypto(encryptionKey));
        settings.forEach((key, value) -> properties.put(key.replace(":", "__"), value));
        LOG.info(settings.size() + " shared settings loaded from the database (" + settingsEnvironment + ").");

        return properties;
    }

    /**
     * App_settings'ten bu ortamın silinmemiş satırlarını okur ve şifreli olanları çözer.
     *
     * @param dataSource Spring.datasource.* ayarları
     * @param settingsEnvironment Ortam adı (Production / Development)
     * @param crypto Çözücü
     * @return Anahtar ("Jwt:SecretKey") => değer
     */
    private static Map<String, String> loadSettings(Map<String, Object> dataSource, String settingsEnvironment, AppSettingsCrypto crypto) {
        String sql = "select key, value, is_encrypted from matchforecast.app_settings "
            + "where environment = ? and target_project = ? and is_deleted = false";
        Map<String, String> settings = new LinkedHashMap<>();
        try (Connection connection = DriverManager.getConnection(
                (String) dataSource.get("spring.datasource.url"),
                (String) dataSource.get("spring.datasource.username"),
                (String) dataSource.get("spring.datasource.password"));
             PreparedStatement statement = connection.prepareStatement(sql)) {
            statement.setString(1, settingsEnvironment);
            statement.setString(2, TARGET_PROJECT);
            try (ResultSet rows = statement.executeQuery()) {
                while (rows.next()) {
                    String value = rows.getString("value");
                    settings.put(rows.getString("key"), rows.getBoolean("is_encrypted") ? crypto.decrypt(value) : value);
                }
            }
        } catch (SQLException ex) {
            throw new IllegalStateException("Shared settings could not be read from app_settings.", ex);
        }

        return settings;
    }
}