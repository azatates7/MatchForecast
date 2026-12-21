package com.matchforecast.backendv2.admin;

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
 * Gruplar: kullanıcılara toplu rol vermek için (gruba verilen roller her üyeye geçer; token'a yansır); v1'deki GroupsController'ın iş kuralları.
 * Admin rolü veren bir grupta silme / Admin rolünü kaldırma / üye çıkarma, Admin'liği yalnızca bu gruptan gelen kullanıcıları etkiler: isteği yapan kişi bunlardan biriyse veya hiç aktif Admin kalmayacaksa reddedilir (AdminGuard).
 */
@Service
public class GroupAdmin {

    private final JdbcClient jdbc;
    private final AdminGuard guard;
    private final Clock clock;

    /**
     * Grup; v1'deki GroupResponse.
     *
     * @param id Grup id
     * @param name Ad
     * @param description Açıklama
     * @param roleIds Grubun rolleri
     * @param memberIds Üyeler
     */
    public record GroupView(int id, String name, String description, List<Integer> roleIds, List<Integer> memberIds) {
    }

    /**
     * @param id Oluşan grubun id'si; hata varsa null
     * @param result Sonuç
     */
    public record Created(Integer id, AdminResult result) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param guard Admin koruması
     * @param clock Saat
     */
    public GroupAdmin(JdbcClient jdbc, AdminGuard guard, Clock clock) {
        this.jdbc = jdbc;
        this.guard = guard;
        this.clock = clock;
    }

    /**
     * @return Tüm gruplar (ada göre)
     */
    public List<GroupView> list() {
        return withLinks(jdbc.sql("select id, name, description from matchforecast.groups order by name")
            .query((rs, row) -> new GroupView(rs.getInt(1), rs.getString(2), rs.getString(3), List.of(), List.of()))
            .list());
    }

    /**
     * @param id Grup id
     * @return Grup; yoksa boş
     */
    public Optional<GroupView> get(int id) {
        return withLinks(jdbc.sql("select id, name, description from matchforecast.groups where id = :id")
            .param("id", id)
            .query((rs, row) -> new GroupView(rs.getInt(1), rs.getString(2), rs.getString(3), List.of(), List.of()))
            .list()).stream().findFirst();
    }

    /**
     * @param name Ad (boşlukları atılır)
     * @param description Açıklama
     * @return Oluşan grubun id'si ya da 409 (aynı adda grup var)
     */
    @Transactional
    public Created create(String name, String description) {
        String trimmed = name.strip();
        if (LinkTables.nameTaken(jdbc, "groups", trimmed, null)) {
            return new Created(null, duplicateName());
        }

        int id = jdbc.sql("""
                insert into matchforecast.groups (name, description, created_by, status, is_deleted)
                values (:name, :description, 'System', 0, false) returning id
                """)
            .param("name", trimmed)
            .param("description", description)
            .query(Integer.class)
            .single();

        return new Created(id, AdminResult.ok());
    }

    /**
     * @param id Grup id
     * @param name Ad
     * @param description Açıklama
     * @return Sonuç
     */
    @Transactional
    public AdminResult update(int id, String name, String description) {
        Optional<String> current = jdbc.sql("select name from matchforecast.groups where id = :id").param("id", id).query(String.class).optional();
        if (current.isEmpty()) {
            return AdminResult.notFound();
        }

        String trimmed = name.strip();
        if (!trimmed.equals(current.get()) && LinkTables.nameTaken(jdbc, "groups", trimmed, id)) {
            return duplicateName();
        }

        jdbc.sql("update matchforecast.groups set name = :name, description = :description, updated_at = :now where id = :id")
            .param("id", id)
            .param("name", trimmed)
            .param("description", description)
            .param("now", now())
            .update();

        return AdminResult.ok();
    }

    /**
     * Grubu siler; üyelikler ve rol atamaları da DB'de cascade ile silinir, kullanıcıların kendisi silinmez.
     *
     * @param id Grup id
     * @param currentUserId İsteği yapan
     * @return Sonuç
     */
    @Transactional
    public AdminResult delete(int id, Integer currentUserId) {
        if (!exists(id)) {
            return AdminResult.notFound();
        }

        String error = guard.checkLoss(guard.adminsOnlyViaGroup(id, null), currentUserId);
        if (error != null) {
            return AdminResult.badRequest(error);
        }

        jdbc.sql("delete from matchforecast.groups where id = :id").param("id", id).update();

        return AdminResult.ok();
    }

    /**
     * Grubun rollerini verilen listeyle değiştirir. Grup Admin rolünü kaybediyorsa, Admin'liği yalnızca bu gruptan gelen üyeler etkilenir.
     *
     * @param id Grup id
     * @param roleIds Rollerin tamamı
     * @param currentUserId İsteği yapan
     * @return Sonuç
     */
    @Transactional
    public AdminResult setRoles(int id, List<Integer> roleIds, Integer currentUserId) {
        if (!exists(id)) {
            return AdminResult.notFound();
        }

        Set<Integer> ids = new LinkedHashSet<>(roleIds);
        if (LinkTables.count(jdbc, "roles", ids) != ids.size()) {
            return AdminResult.badRequest(Lang.t("Listede bulunmayan bir rol id'si var.", "The list contains an unknown role id."));
        }

        Integer adminRoleId = jdbc.sql("select id from matchforecast.roles where name = :name").param("name", AdminGuard.ADMIN_ROLE)
            .query(Integer.class).optional().orElse(null);
        if (!ids.contains(adminRoleId)) {
            String error = guard.checkLoss(guard.adminsOnlyViaGroup(id, null), currentUserId);
            if (error != null) {
                return AdminResult.badRequest(error);
            }
        }

        LinkTables.replace(jdbc, "group_roles", "group_id", id, "role_id", ids, true, now());
        touch(id);

        return AdminResult.ok();
    }

    /**
     * Grubun üyelerini verilen listeyle değiştirir. Çıkarılan üyelerden Admin'liği yalnızca bu gruptan gelenler etkilenir (grup Admin vermiyorsa kimse).
     *
     * @param id Grup id
     * @param userIds Üyelerin tamamı
     * @param currentUserId İsteği yapan
     * @return Sonuç
     */
    @Transactional
    public AdminResult setUsers(int id, List<Integer> userIds, Integer currentUserId) {
        if (!exists(id)) {
            return AdminResult.notFound();
        }

        Set<Integer> ids = new LinkedHashSet<>(userIds);
        if (LinkTables.count(jdbc, "users", ids) != ids.size()) {
            return AdminResult.badRequest(Lang.t("Listede bulunmayan bir kullanıcı id'si var.", "The list contains an unknown user id."));
        }

        List<Integer> removed = jdbc.sql("select user_id from matchforecast.user_groups where group_id = :id").param("id", id)
            .query(Integer.class).list().stream().filter(userId -> !ids.contains(userId)).toList();
        if (!removed.isEmpty()) {
            String error = guard.checkLoss(guard.adminsOnlyViaGroup(id, removed), currentUserId);
            if (error != null) {
                return AdminResult.badRequest(error);
            }
        }

        LinkTables.replace(jdbc, "user_groups", "group_id", id, "user_id", ids, true, now());
        touch(id);

        return AdminResult.ok();
    }

    private List<GroupView> withLinks(List<GroupView> groups) {
        if (groups.isEmpty()) {
            return groups;
        }

        Map<Integer, List<Integer>> roles = LinkTables.grouped(jdbc, "select group_id, role_id from matchforecast.group_roles order by role_id");
        Map<Integer, List<Integer>> members = LinkTables.grouped(jdbc, "select group_id, user_id from matchforecast.user_groups order by user_id");

        return groups.stream().map(g -> new GroupView(g.id(), g.name(), g.description(), roles.getOrDefault(g.id(), List.of()),
            members.getOrDefault(g.id(), List.of()))).toList();
    }

    private boolean exists(int id) {
        return jdbc.sql("select count(*) from matchforecast.groups where id = :id").param("id", id).query(Long.class).single() > 0;
    }

    private void touch(int id) {
        jdbc.sql("update matchforecast.groups set updated_at = :now where id = :id").param("id", id).param("now", now()).update();
    }

    private OffsetDateTime now() {
        return OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
    }

    private static AdminResult duplicateName() {
        return AdminResult.conflict(Lang.t("Bu adda bir grup zaten var.", "A group with this name already exists."));
    }
}