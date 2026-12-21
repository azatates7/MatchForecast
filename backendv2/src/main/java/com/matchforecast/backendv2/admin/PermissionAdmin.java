package com.matchforecast.backendv2.admin;

import java.sql.ResultSet;
import java.sql.SQLException;
import java.time.Clock;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Optional;

import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.web.Lang;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Yetki tanımları; v1'deki PermissionsController'ın iş kuralları.
 * Sistem yetkileri (is_system, seed ile gelir) kod tarafından kontrol edildiği için anahtarı değiştirilemez ve silinemez; adı / açıklaması değiştirilebilir.
 * Anahtarlar küçük harfle saklanır (unique index harf duyarlı).
 */
@Service
public class PermissionAdmin {

    private static final String SELECT_PERMISSIONS = "select id, key, name, name_en, description, is_system from matchforecast.permissions";

    private final JdbcClient jdbc;
    private final Clock clock;

    /**
     * Yetki; v1'deki PermissionResponse.
     *
     * @param id Yetki id
     * @param key Anahtar (ör. users.view)
     * @param name Ad (Türkçe)
     * @param nameEn Ad (İngilizce)
     * @param description Açıklama
     * @param isSystem Sistem yetkisi mi
     * @param roleIds Yetkinin verildiği roller
     */
    public record PermissionView(int id, String key, String name, String nameEn, String description, boolean isSystem, List<Integer> roleIds) {
    }

    /**
     * @param id Oluşan yetkinin id'si; hata varsa null
     * @param result Sonuç
     */
    public record Created(Integer id, AdminResult result) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param clock Saat
     */
    public PermissionAdmin(JdbcClient jdbc, Clock clock) {
        this.jdbc = jdbc;
        this.clock = clock;
    }

    /**
     * @return Tüm yetkiler (anahtara göre)
     */
    public List<PermissionView> list() {
        return withRoles(jdbc.sql(SELECT_PERMISSIONS + " order by key").query(PermissionAdmin::row).list());
    }

    /**
     * @param id Yetki id
     * @return Yetki; yoksa boş
     */
    public Optional<PermissionView> get(int id) {
        return withRoles(jdbc.sql(SELECT_PERMISSIONS + " where id = :id").param("id", id).query(PermissionAdmin::row).list()).stream().findFirst();
    }

    /**
     * @param key Anahtar
     * @param name Ad
     * @param nameEn İngilizce ad
     * @param description Açıklama
     * @return Oluşan yetkinin id'si ya da 409 (anahtar tanımlı)
     */
    @Transactional
    public Created create(String key, String name, String nameEn, String description) {
        String normalized = normalize(key);
        if (keyTaken(normalized)) {
            return new Created(null, duplicateKey());
        }

        int id = jdbc.sql("""
                insert into matchforecast.permissions (key, name, name_en, description, is_system)
                values (:key, :name, :nameEn, :description, false) returning id
                """)
            .param("key", normalized)
            .param("name", name.strip())
            .param("nameEn", nameEn.strip())
            .param("description", description)
            .query(Integer.class)
            .single();

        return new Created(id, AdminResult.ok());
    }

    /**
     * @param id Yetki id
     * @param key Yeni anahtar; null ise değişmez (sistem yetkisinde değiştirilemez)
     * @param name Ad
     * @param nameEn İngilizce ad
     * @param description Açıklama
     * @return Sonuç
     */
    @Transactional
    public AdminResult update(int id, String key, String name, String nameEn, String description) {
        Optional<Map.Entry<String, Boolean>> current = jdbc.sql("select key, is_system from matchforecast.permissions where id = :id")
            .param("id", id)
            .query((rs, row) -> Map.entry(rs.getString(1), rs.getBoolean(2)))
            .optional();
        if (current.isEmpty()) {
            return AdminResult.notFound();
        }

        String newKey = current.get().getKey();
        if (key != null && !normalize(key).equals(newKey)) {
            if (current.get().getValue()) {
                return AdminResult.badRequest(Lang.t("Sistem yetkilerinin anahtarı değiştirilemez; kod bu anahtarı kontrol ediyor.",
                    "The key of a system permission cannot be changed; the code checks this key."));
            }

            newKey = normalize(key);
            if (keyTaken(newKey)) {
                return duplicateKey();
            }
        }

        jdbc.sql("""
                update matchforecast.permissions set key = :key, name = :name, name_en = :nameEn, description = :description, updated_at = :now
                where id = :id
                """)
            .param("id", id)
            .param("key", newKey)
            .param("name", name.strip())
            .param("nameEn", nameEn.strip())
            .param("description", description)
            .param("now", OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL)))
            .update();

        return AdminResult.ok();
    }

    /**
     * Yetkiyi siler; rollere yapılmış atamaları da DB'de cascade ile silinir (token'larda bir sonraki yenilemeye kadar kalır).
     *
     * @param id Yetki id
     * @return Sonuç (400 sistem yetkisi)
     */
    @Transactional
    public AdminResult delete(int id) {
        Optional<Boolean> system = jdbc.sql("select is_system from matchforecast.permissions where id = :id").param("id", id)
            .query(Boolean.class).optional();
        if (system.isEmpty()) {
            return AdminResult.notFound();
        }

        if (system.get()) {
            return AdminResult.badRequest(Lang.t("Sistem yetkileri silinemez.", "System permissions cannot be deleted."));
        }

        jdbc.sql("delete from matchforecast.permissions where id = :id").param("id", id).update();

        return AdminResult.ok();
    }

    /**
     * @param key Anahtar
     * @return Boşluksuz, küçük harf
     */
    static String normalize(String key) {
        return key.strip().toLowerCase(Locale.ROOT);
    }

    private boolean keyTaken(String key) {
        return jdbc.sql("select count(*) from matchforecast.permissions where key = :key").param("key", key).query(Long.class).single() > 0;
    }

    private List<PermissionView> withRoles(List<PermissionView> permissions) {
        if (permissions.isEmpty()) {
            return permissions;
        }

        Map<Integer, List<Integer>> roles = LinkTables.grouped(jdbc,
            "select permission_id, role_id from matchforecast.role_permissions order by role_id");

        return permissions.stream().map(p -> new PermissionView(p.id(), p.key(), p.name(), p.nameEn(), p.description(), p.isSystem(),
            roles.getOrDefault(p.id(), List.of()))).toList();
    }

    private static PermissionView row(ResultSet rs, int row) throws SQLException {
        return new PermissionView(rs.getInt("id"), rs.getString("key"), rs.getString("name"), rs.getString("name_en"), rs.getString("description"),
            rs.getBoolean("is_system"), List.of());
    }

    private static AdminResult duplicateKey() {
        return AdminResult.conflict(Lang.t("Bu yetki anahtarı zaten tanımlı.", "This permission key already exists."));
    }
}