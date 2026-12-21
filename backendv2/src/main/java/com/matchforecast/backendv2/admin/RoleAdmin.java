package com.matchforecast.backendv2.admin;

import java.sql.ResultSet;
import java.sql.SQLException;
import java.time.Clock;
import java.time.OffsetDateTime;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;

import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.web.Lang;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Roller; v1'deki RolesController'ın iş kuralları.
 * Sistem rolleri (Admin, User, Guest) kodda adıyla kullanıldığı için yeniden adlandırılamaz ve silinemez.
 * Admin tüm yetkilere örtük olarak sahiptir; yetki listesi düzenlenemez. Yetki değişiklikleri kullanıcılara bir sonraki token yenilemesinde yansır.
 */
@Service
public class RoleAdmin {

    private static final String SELECT_ROLES = """
        select r.id, r.name, r.description, r.is_system,
               (select count(*) from matchforecast.user_roles ur where ur.role_id = r.id) as user_count,
               (select count(*) from matchforecast.group_roles gr where gr.role_id = r.id) as group_count
        from matchforecast.roles r
        """;

    private final JdbcClient jdbc;
    private final Clock clock;

    /**
     * Rol; v1'deki RoleResponse.
     *
     * @param id Rol id
     * @param name Ad
     * @param description Açıklama
     * @param isSystem Sistem rolü mü (adı değişmez, silinmez)
     * @param hasAllPermissions Admin: tüm yetkilere örtük olarak sahip
     * @param permissionIds Atanmış yetkiler
     * @param userCount Doğrudan atanmış kullanıcı sayısı
     * @param groupCount Atanmış grup sayısı
     */
    public record RoleView(int id, String name, String description, boolean isSystem, boolean hasAllPermissions, List<Integer> permissionIds,
                           int userCount, int groupCount) {
    }

    /**
     * @param id Oluşan rolün id'si; hata varsa null
     * @param result Sonuç
     */
    public record Created(Integer id, AdminResult result) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param clock Saat
     */
    public RoleAdmin(JdbcClient jdbc, Clock clock) {
        this.jdbc = jdbc;
        this.clock = clock;
    }

    /**
     * @return Tüm roller (ada göre)
     */
    public List<RoleView> list() {
        return withPermissions(jdbc.sql(SELECT_ROLES + " order by r.name").query(RoleAdmin::row).list());
    }

    /**
     * @param id Rol id
     * @return Rol; yoksa boş
     */
    public Optional<RoleView> get(int id) {
        return withPermissions(jdbc.sql(SELECT_ROLES + " where r.id = :id").param("id", id).query(RoleAdmin::row).list()).stream().findFirst();
    }

    /**
     * @param name Ad (boşlukları atılır)
     * @param description Açıklama
     * @return Oluşan rolün id'si ya da 409 (aynı adda rol var)
     */
    @Transactional
    public Created create(String name, String description) {
        String trimmed = name.strip();
        if (LinkTables.nameTaken(jdbc, "roles", trimmed, null)) {
            return new Created(null, duplicateName());
        }

        int id = jdbc.sql("""
                insert into matchforecast.roles (name, description, is_system, created_by, status, is_deleted)
                values (:name, :description, false, 'System', 0, false) returning id
                """)
            .param("name", trimmed)
            .param("description", description)
            .query(Integer.class)
            .single();

        return new Created(id, AdminResult.ok());
    }

    /**
     * @param id Rol id
     * @param name Ad (sistem rolünde değişemez)
     * @param description Açıklama
     * @return Sonuç
     */
    @Transactional
    public AdminResult update(int id, String name, String description) {
        Optional<Map.Entry<String, Boolean>> role = jdbc.sql("select name, is_system from matchforecast.roles where id = :id")
            .param("id", id)
            .query((rs, row) -> Map.entry(rs.getString(1), rs.getBoolean(2)))
            .optional();
        if (role.isEmpty()) {
            return AdminResult.notFound();
        }

        String trimmed = name.strip();
        if (!trimmed.equals(role.get().getKey())) {
            if (role.get().getValue()) {
                return AdminResult.badRequest(Lang.t("Sistem rollerinin adı değiştirilemez.", "System roles cannot be renamed."));
            }

            if (LinkTables.nameTaken(jdbc, "roles", trimmed, id)) {
                return duplicateName();
            }
        }

        jdbc.sql("update matchforecast.roles set name = :name, description = :description, updated_at = :now where id = :id")
            .param("id", id)
            .param("name", trimmed)
            .param("description", description)
            .param("now", now())
            .update();

        return AdminResult.ok();
    }

    /**
     * Kullanıcıya veya gruba atanmış bir rol yalnızca force=true ile silinir (atamalar da DB'de cascade ile silinir).
     *
     * @param id Rol id
     * @param force Atanmış olsa da sil
     * @return Sonuç (400 sistem rolü, 409 atanmış)
     */
    @Transactional
    public AdminResult delete(int id, boolean force) {
        Optional<RoleView> role = get(id);
        if (role.isEmpty()) {
            return AdminResult.notFound();
        }

        if (role.get().isSystem()) {
            return AdminResult.badRequest(Lang.t("Sistem rolleri silinemez.", "System roles cannot be deleted."));
        }

        int users = role.get().userCount();
        int groups = role.get().groupCount();
        if (!force && (users > 0 || groups > 0)) {
            return AdminResult.conflict(Lang.t(
                "Bu rol " + users + " kullanıcıya ve " + groups + " gruba atanmış. Yine de silmek için onaylayın (force=true).",
                "This role is assigned to " + users + " users and " + groups + " groups. Confirm to delete anyway (force=true)."));
        }

        jdbc.sql("delete from matchforecast.roles where id = :id").param("id", id).update();

        return AdminResult.ok();
    }

    /**
     * Rolün yetkilerini verilen listeyle değiştirir (listede olmayanlar kaldırılır, yeniler eklenir). Admin rolü için kullanılamaz.
     *
     * @param id Rol id
     * @param permissionIds Yetkilerin tamamı
     * @return Sonuç
     */
    @Transactional
    public AdminResult setPermissions(int id, List<Integer> permissionIds) {
        Optional<String> name = jdbc.sql("select name from matchforecast.roles where id = :id").param("id", id).query(String.class).optional();
        if (name.isEmpty()) {
            return AdminResult.notFound();
        }

        if (AdminGuard.ADMIN_ROLE.equals(name.get())) {
            return AdminResult.badRequest(Lang.t("Admin rolü tüm yetkilere sahiptir; yetkileri düzenlenemez.",
                "The Admin role has every permission; its permissions cannot be edited."));
        }

        Set<Integer> ids = new LinkedHashSet<>(permissionIds);
        if (LinkTables.count(jdbc, "permissions", ids) != ids.size()) {
            return AdminResult.badRequest(Lang.t("Listede bulunmayan bir yetki id'si var.", "The list contains an unknown permission id."));
        }

        LinkTables.replace(jdbc, "role_permissions", "role_id", id, "permission_id", ids, false, now());
        jdbc.sql("update matchforecast.roles set updated_at = :now where id = :id").param("id", id).param("now", now()).update();

        return AdminResult.ok();
    }

    private List<RoleView> withPermissions(List<RoleView> roles) {
        if (roles.isEmpty()) {
            return roles;
        }

        Map<Integer, List<Integer>> permissions = LinkTables.grouped(jdbc,
            "select role_id, permission_id from matchforecast.role_permissions order by permission_id");

        return roles.stream().map(r -> new RoleView(r.id(), r.name(), r.description(), r.isSystem(), r.hasAllPermissions(),
            permissions.getOrDefault(r.id(), List.of()), r.userCount(), r.groupCount())).toList();
    }

    private static RoleView row(ResultSet rs, int row) throws SQLException {
        String name = rs.getString("name");

        return new RoleView(rs.getInt("id"), name, rs.getString("description"), rs.getBoolean("is_system"), AdminGuard.ADMIN_ROLE.equals(name),
            List.of(), rs.getInt("user_count"), rs.getInt("group_count"));
    }

    private OffsetDateTime now() {
        return OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
    }

    private static AdminResult duplicateName() {
        return AdminResult.conflict(Lang.t("Bu adda bir rol zaten var.", "A role with this name already exists."));
    }
}