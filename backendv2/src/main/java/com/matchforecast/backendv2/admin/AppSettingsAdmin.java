package com.matchforecast.backendv2.admin;

import java.sql.ResultSet;
import java.sql.SQLException;
import java.time.Clock;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Optional;
import java.util.UUID;

import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.settings.AppSettingsCrypto;
import org.springframework.core.env.Environment;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * Veritabanındaki uygulama ayarları (app_settings; v1 ile ortak tablo); v1'deki AppSettingsController'ın iş kuralları.
 * Değişiklikler v1'de de v2'de de uygulama yeniden başlatılınca geçerli olur: ayarlar açılışta bir kez okunur (v2'de SharedSettingsInitializer).
 * Şifreli değerler (is_encrypted) listede maskelenir; reveal=true ile çözülmüş hali okunur. Şifreleme v1 ile aynı anahtar ve biçim (AppSettingsCrypto).
 */
@Service
public class AppSettingsAdmin {

    public static final String MASK = "********";

    private static final String SELECT = """
        select id, key, value, is_encrypted, description, target_project, environment, created_at, updated_at, updated_by
        from matchforecast.app_settings
        """;

    private final JdbcClient jdbc;
    private final Environment environment;
    private final Clock clock;
    private AppSettingsCrypto crypto;

    /**
     * Ayar; v1'deki AppSettingResponse. Zamanlar İstanbul saatiyle.
     *
     * @param id Ayar id
     * @param key Anahtar (ör. "Jwt:SecretKey")
     * @param value Değer; şifreliyse maske (reveal hariç)
     * @param isEncrypted Şifreli mi
     * @param description Açıklama
     * @param targetProject Hedef proje (ör. MatchForecast.Api)
     * @param environment Ortam (Production / Development)
     * @param createdAt Oluşturulma
     * @param updatedAt Son değişiklik
     * @param updatedBy Son değiştiren
     */
    public record SettingView(UUID id, String key, String value, boolean isEncrypted, String description, String targetProject, String environment,
                              OffsetDateTime createdAt, OffsetDateTime updatedAt, String updatedBy) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param environment Spring ortamı (ASPNETCORE_ENVIRONMENT ve AppSettings__EncryptionKey)
     * @param clock Saat
     */
    public AppSettingsAdmin(JdbcClient jdbc, Environment environment, Clock clock) {
        this.jdbc = jdbc;
        this.environment = environment;
        this.clock = clock;
    }

    /**
     * @return Uygulamanın çalıştığı ortamın adı (v1'deki IWebHostEnvironment.EnvironmentName)
     */
    public String currentEnvironment() {
        return environment.getProperty("ASPNETCORE_ENVIRONMENT", "Development");
    }

    /**
     * @param env Ortam; boşsa uygulamanın ortamı
     * @param targetProject Hedef proje; boşsa hepsi
     * @return Ayarlar (projeye, sonra anahtara göre); şifreli değerler maskeli
     */
    public List<SettingView> list(String env, String targetProject) {
        String environmentName = env == null || env.isBlank() ? currentEnvironment() : env;
        boolean byProject = targetProject != null && !targetProject.isBlank();
        JdbcClient.StatementSpec spec = jdbc.sql(SELECT + " where environment = :environment" + (byProject ? " and target_project = :targetProject" : "")
                + " order by target_project, key")
            .param("environment", environmentName);
        if (byProject) {
            spec = spec.param("targetProject", targetProject);
        }

        return spec.query((rs, row) -> row(rs, false)).list();
    }

    /**
     * @param id Ayar id
     * @param reveal Şifreli değer çözülmüş haliyle dönsün mü
     * @return Ayar; yoksa boş
     */
    public Optional<SettingView> get(UUID id, boolean reveal) {
        return jdbc.sql(SELECT + " where id = :id").param("id", id).query((rs, row) -> row(rs, reveal)).optional();
    }

    /**
     * Değeri, açıklamayı veya şifreleme durumunu günceller. Value null gönderilirse mevcut değer korunur (ör. yalnızca açıklama değişiyorsa gizli değeri tekrar yazmak gerekmez).
     *
     * @param id Ayar id
     * @param value Yeni değer (açık); null ise mevcut değer
     * @param isEncrypted Şifreli saklansın mı
     * @param description Açıklama
     * @param updatedBy Değiştiren kullanıcı adı
     * @return Sonuç
     */
    public AdminResult update(UUID id, String value, boolean isEncrypted, String description, String updatedBy) {
        Optional<String[]> current = jdbc.sql("select value, is_encrypted from matchforecast.app_settings where id = :id")
            .param("id", id)
            .query((rs, row) -> new String[] {rs.getString(1), String.valueOf(rs.getBoolean(2))})
            .optional();
        if (current.isEmpty()) {
            return AdminResult.notFound();
        }

        String plain = value != null ? value : Boolean.parseBoolean(current.get()[1]) ? crypto().decrypt(current.get()[0]) : current.get()[0];
        jdbc.sql("""
                update matchforecast.app_settings set value = :value, is_encrypted = :isEncrypted, description = :description,
                    updated_at = :now, updated_by = :updatedBy
                where id = :id
                """)
            .param("id", id)
            .param("value", isEncrypted ? crypto().encrypt(plain) : plain)
            .param("isEncrypted", isEncrypted)
            .param("description", description)
            .param("now", OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL)))
            .param("updatedBy", updatedBy)
            .update();

        return AdminResult.ok();
    }

    /**
     * Ayarı siler. Anahtar v1'in appsettings / env'inde de tanımlıysa v1'in sonraki açılışında oradaki değerle yeniden eklenir; yani silmek "varsayılan değere dön" anlamına gelir.
     *
     * @param id Ayar id
     * @return Sonuç
     */
    public AdminResult delete(UUID id) {
        int deleted = jdbc.sql("delete from matchforecast.app_settings where id = :id").param("id", id).update();

        return deleted == 0 ? AdminResult.notFound() : AdminResult.ok();
    }

    private SettingView row(ResultSet rs, boolean reveal) throws SQLException {
        boolean encrypted = rs.getBoolean("is_encrypted");
        String value = rs.getString("value");
        String shown = !encrypted ? value : reveal ? crypto().decrypt(value) : MASK;

        return new SettingView(rs.getObject("id", UUID.class), rs.getString("key"), shown, encrypted, rs.getString("description"),
            rs.getString("target_project"), rs.getString("environment"), istanbul(rs, "created_at"), istanbul(rs, "updated_at"),
            rs.getString("updated_by"));
    }

    /**
     * @return AES-GCM şifreleyici (v1'in AppSettings__EncryptionKey anahtarı); yalnızca gerektiğinde kurulur
     */
    private AppSettingsCrypto crypto() {
        AppSettingsCrypto current = crypto;
        if (current == null) {
            current = new AppSettingsCrypto(environment.getProperty("AppSettings__EncryptionKey", ""));
            crypto = current;
        }

        return current;
    }

    private static OffsetDateTime istanbul(ResultSet rs, String column) throws SQLException {
        OffsetDateTime value = rs.getObject(column, OffsetDateTime.class);

        return value == null ? null : value.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime();
    }
}