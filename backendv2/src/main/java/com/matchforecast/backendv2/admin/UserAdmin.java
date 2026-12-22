package com.matchforecast.backendv2.admin;

import java.sql.ResultSet;
import java.sql.SQLException;
import java.time.Clock;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Optional;
import java.util.Set;

import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.security.IdentityPasswordHasher;
import com.matchforecast.backendv2.web.Lang;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Kullanıcı yönetimi (admin paneli => Kullanıcılar); v1'deki UsersController'ın iş kuralları.
 * Kilitlenme koruması: kimse kendi hesabını pasife alamaz / silemez, kendi Admin'liğini (doğrudan rol veya Admin rolü veren grup) kaldıramaz; son aktif Admin de pasife alınamaz, silinemez ve Admin'liği kaldırılamaz (AdminGuard).
 * Şifre hash'i hiçbir zaman dışarı çıkmaz. Kullanıcı adı ve e-posta küçük harfe çevrilir (unique index büyük / küçük harf duyarlı; iki ayrı kayıt olmasın).
 * Pasife alma, şifre belirleme ve 2FA sıfırlama kullanıcının açık oturumlarını (refresh token) kapatır.
 */
@Service
public class UserAdmin {

    private static final String SELECT_USERS = """
        select id, user_name, email, display_name, is_active, email_confirmed, created_at, updated_at, last_login_at, is_deleted
        from matchforecast.users
        """;

    private final JdbcClient jdbc;
    private final AdminGuard guard;
    private final PermissionResolver permissions;
    private final Clock clock;
    private final IdentityPasswordHasher hasher = new IdentityPasswordHasher();

    /**
     * Kullanıcı (şifre hash'i ve 2FA bilgileri olmadan); v1'deki UserResponse. Zamanlar İstanbul saatiyle.
     *
     * @param id Kullanıcı id
     * @param userName Kullanıcı adı
     * @param email E-posta
     * @param displayName Görünen ad
     * @param isActive Aktif mi
     * @param emailConfirmed E-posta doğrulandı mı
     * @param createdAt Oluşturulma
     * @param updatedAt Son değişiklik
     * @param lastLoginAt Son giriş
     * @param roles Doğrudan roller (ada göre)
     * @param groups Gruplar (ada göre)
     * @param permissions Etkin yetkiler (roller + grupların rolleri; Admin'de tümü)
     * @param isDeleted Hesabını silmiş mi
     */
    public record UserView(int id, String userName, String email, String displayName, boolean isActive, boolean emailConfirmed,
                           OffsetDateTime createdAt, OffsetDateTime updatedAt, OffsetDateTime lastLoginAt, List<String> roles, List<String> groups,
                           List<String> permissions, boolean isDeleted) {
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param guard Admin koruması
     * @param permissions Etkin yetkiler
     * @param clock Saat
     */
    public UserAdmin(JdbcClient jdbc, AdminGuard guard, PermissionResolver permissions, Clock clock) {
        this.jdbc = jdbc;
        this.guard = guard;
        this.permissions = permissions;
        this.clock = clock;
    }

    /**
     * @return Tüm kullanıcılar (id sırasıyla)
     */
    public List<UserView> list() {
        return withAccess(jdbc.sql(SELECT_USERS + " order by id").query(UserAdmin::row).list());
    }

    /**
     * @param id Kullanıcı id
     * @return Kullanıcı; yoksa boş
     */
    public Optional<UserView> get(int id) {
        List<UserView> users = jdbc.sql(SELECT_USERS + " where id = :id").param("id", id).query(UserAdmin::row).list();

        return withAccess(users).stream().findFirst();
    }

    /**
     * Yeni kullanıcı: rolü / grubu yok, e-postası doğrulanmamış.
     *
     * @param userName Kullanıcı adı
     * @param email E-posta
     * @param displayName Görünen ad
     * @param password Şifre
     * @return Oluşan kullanıcının id'si ya da hata (409)
     */
    @Transactional
    public Created create(String userName, String email, String displayName, String password) {
        String name = normalize(userName);
        String mail = normalize(email);
        if (exists("user_name", name)) {
            return new Created(null, AdminResult.conflict(Lang.t("Bu kullanıcı adı kullanılıyor.", "This user name is already taken.",
                "Dieser Benutzername ist bereits vergeben.")));
        }

        if (exists("email", mail)) {
            return new Created(null, emailTaken());
        }

        int id = jdbc.sql("""
                insert into matchforecast.users
                    (user_name, email, display_name, password_hash, email_confirmed, two_factor_enabled, is_active, is_deleted,
                     failed_login_count, kickoff_notifications_off, lineup_notifications_off)
                values (:userName, :email, :displayName, :passwordHash, false, false, true, false, 0, false, false)
                returning id
                """)
            .param("userName", name)
            .param("email", mail)
            .param("displayName", displayName)
            .param("passwordHash", hasher.hash(password))
            .query(Integer.class)
            .single();

        return new Created(id, AdminResult.ok());
    }

    /**
     * @param id Oluşan kullanıcının id'si; hata varsa null
     * @param result Sonuç
     */
    public record Created(Integer id, AdminResult result) {
    }

    /**
     * E-posta, görünen ad ve aktiflik. E-posta değişirse doğrulanmamış sayılır; pasife alınan kullanıcının oturumları kapatılır.
     *
     * @param id Kullanıcı id
     * @param email E-posta
     * @param displayName Görünen ad
     * @param isActive Aktif mi
     * @param currentUserId İsteği yapan
     * @return Sonuç
     */
    @Transactional
    public AdminResult update(int id, String email, String displayName, boolean isActive, Integer currentUserId) {
        Optional<Map.Entry<String, Boolean>> current = jdbc.sql("select email, is_active from matchforecast.users where id = :id")
            .param("id", id)
            .query((rs, row) -> Map.entry(rs.getString(1), rs.getBoolean(2)))
            .optional();
        if (current.isEmpty()) {
            return AdminResult.notFound();
        }

        if (current.get().getValue() && !isActive) {
            if (currentUserId != null && id == currentUserId) {
                return AdminResult.badRequest(Lang.t("Kendi hesabınızı pasife alamazsınız.", "You cannot deactivate your own account."));
            }

            AdminResult refused = checkAdminLoss(id, currentUserId);
            if (!refused.succeeded()) {
                return refused;
            }
        }

        String mail = normalize(email);
        boolean emailChanged = !mail.equals(current.get().getKey());
        if (emailChanged && exists("email", mail)) {
            return emailTaken();
        }

        jdbc.sql("""
                update matchforecast.users set email = :email, email_confirmed = case when :emailChanged then false else email_confirmed end,
                    display_name = :displayName, is_active = :isActive, updated_at = :now
                where id = :id
                """)
            .param("id", id)
            .param("email", mail)
            .param("emailChanged", emailChanged)
            .param("displayName", displayName)
            .param("isActive", isActive)
            .param("now", now())
            .update();

        // Pasife alınan kullanıcı refresh token ile oturumunu uzatamasın.
        if (!isActive) {
            revokeSessions(id);
        }

        return AdminResult.ok();
    }

    /**
     * Şifreyi belirler / sıfırlar ve tüm açık oturumları kapatır.
     *
     * @param id Kullanıcı id
     * @param password Yeni şifre
     * @return Sonuç
     */
    @Transactional
    public AdminResult setPassword(int id, String password) {
        int updated = jdbc.sql("update matchforecast.users set password_hash = :hash, updated_at = :now where id = :id")
            .param("id", id)
            .param("hash", hasher.hash(password))
            .param("now", now())
            .update();
        if (updated == 0) {
            return AdminResult.notFound();
        }

        revokeSessions(id);

        return AdminResult.ok();
    }

    /**
     * İki adımlı doğrulamayı kapatır (telefonunu ve kurtarma kodlarını kaybeden kullanıcı için); kullanıcı sonra yalnızca şifreyle girip yeniden kurabilir. Açık oturumları da kapatılır.
     *
     * @param id Kullanıcı id
     * @return Sonuç
     */
    @Transactional
    public AdminResult resetTwoFactor(int id) {
        int updated = jdbc.sql("""
                update matchforecast.users set two_factor_enabled = false, two_factor_secret = null, two_factor_recovery_codes = null,
                    two_factor_last_used_step = null, updated_at = :now
                where id = :id
                """)
            .param("id", id)
            .param("now", now())
            .update();
        if (updated == 0) {
            return AdminResult.notFound();
        }

        revokeSessions(id);

        return AdminResult.ok();
    }

    /**
     * Hatalı giriş denemeleri yüzünden kilitlenen hesabın kilidini süre dolmadan açar.
     *
     * @param id Kullanıcı id
     * @return Sonuç
     */
    public AdminResult unlock(int id) {
        int updated = jdbc.sql("update matchforecast.users set failed_login_count = 0, lockout_end_at = null where id = :id")
            .param("id", id)
            .update();

        return updated == 0 ? AdminResult.notFound() : AdminResult.ok();
    }

    /**
     * Kullanıcıyı kalıcı siler; rol / grup atamaları, harici login hesapları ve refresh token'lar DB'de cascade ile birlikte silinir.
     *
     * @param id Kullanıcı id
     * @param currentUserId İsteği yapan
     * @return Sonuç
     */
    @Transactional
    public AdminResult delete(int id, Integer currentUserId) {
        if (currentUserId != null && id == currentUserId) {
            return AdminResult.badRequest(Lang.t("Kendi hesabınızı silemezsiniz.", "You cannot delete your own account."));
        }

        AdminResult refused = checkAdminLoss(id, currentUserId);
        if (!refused.succeeded()) {
            return refused;
        }

        int deleted = jdbc.sql("delete from matchforecast.users where id = :id").param("id", id).update();

        return deleted == 0 ? AdminResult.notFound() : AdminResult.ok();
    }

    /**
     * Kullanıcının rollerini verilen listeyle değiştirir (listede olmayanlar kaldırılır, yeniler eklenir; mevcut atamalar korunur).
     *
     * @param id Kullanıcı id
     * @param roleIds Roller
     * @param currentUserId İsteği yapan
     * @return Sonuç
     */
    @Transactional
    public AdminResult setRoles(int id, List<Integer> roleIds, Integer currentUserId) {
        if (!userExists(id)) {
            return AdminResult.notFound();
        }

        Set<Integer> ids = new LinkedHashSet<>(roleIds);
        if (count("roles", ids) != ids.size()) {
            return AdminResult.badRequest(Lang.t("Listede bulunmayan bir rol id'si var.", "The list contains an unknown role id."));
        }

        Integer adminRoleId = jdbc.sql("select id from matchforecast.roles where name = :name").param("name", AdminGuard.ADMIN_ROLE)
            .query(Integer.class).optional().orElse(null);
        boolean adminViaGroups = jdbc.sql("""
                select count(*) from matchforecast.user_groups ug
                join matchforecast.group_roles gr on gr.group_id = ug.group_id
                join matchforecast.roles r on r.id = gr.role_id
                where ug.user_id = :id and r.name = 'Admin'
                """).param("id", id).query(Long.class).single() > 0;
        if (!ids.contains(adminRoleId) && !adminViaGroups) {
            AdminResult refused = checkAdminLoss(id, currentUserId);
            if (!refused.succeeded()) {
                return refused;
            }
        }

        replaceLinks("user_roles", "role_id", id, ids);

        return AdminResult.ok();
    }

    /**
     * Kullanıcının gruplarını verilen listeyle değiştirir (listede olmayanlardan çıkarılır, yenilere eklenir).
     * Admin'liği yalnızca bir gruptan geliyorsa o gruptan çıkarmak da Admin'liği kaldırır.
     *
     * @param id Kullanıcı id
     * @param groupIds Gruplar
     * @param currentUserId İsteği yapan
     * @return Sonuç
     */
    @Transactional
    public AdminResult setGroups(int id, List<Integer> groupIds, Integer currentUserId) {
        if (!userExists(id)) {
            return AdminResult.notFound();
        }

        Set<Integer> ids = new LinkedHashSet<>(groupIds);
        if (count("groups", ids) != ids.size()) {
            return AdminResult.badRequest(Lang.t("Listede bulunmayan bir grup id'si var.", "The list contains an unknown group id."));
        }

        boolean directAdmin = jdbc.sql("""
                select count(*) from matchforecast.user_roles ur join matchforecast.roles r on r.id = ur.role_id
                where ur.user_id = :id and r.name = 'Admin'
                """).param("id", id).query(Long.class).single() > 0;
        if (!directAdmin && !guard.anyGroupGrantsAdmin(ids)) {
            AdminResult refused = checkAdminLoss(id, currentUserId);
            if (!refused.succeeded()) {
                return refused;
            }
        }

        replaceLinks("user_groups", "group_id", id, ids);

        return AdminResult.ok();
    }

    /**
     * Kullanıcı Admin ise ve bu değişiklikle Admin'liğini kaybedecekse: kendisi veya son aktif Admin ise reddedilir.
     */
    private AdminResult checkAdminLoss(int userId, Integer currentUserId) {
        if (!guard.isAdmin(userId)) {
            return AdminResult.ok();
        }

        String error = guard.checkLoss(List.of(userId), currentUserId);

        return error == null ? AdminResult.ok() : AdminResult.badRequest(error);
    }

    /**
     * Atama tablosunda yalnızca fark uygulanır: listede olmayanlar silinir, yeniler eklenir (mevcutların atanma zamanı değişmez).
     */
    private void replaceLinks(String table, String column, int userId, Set<Integer> ids) {
        OffsetDateTime now = now();
        String keep = ids.isEmpty() ? "" : " and " + column + " not in (:ids)";
        JdbcClient.StatementSpec delete = jdbc.sql("delete from matchforecast." + table + " where user_id = :userId" + keep).param("userId", userId);
        if (!ids.isEmpty()) {
            delete = delete.param("ids", ids);
        }

        delete.update();
        for (Integer linkedId : ids) {
            jdbc.sql("insert into matchforecast." + table + " (user_id, " + column + ", created_at, created_by, status, is_deleted)"
                    + " values (:userId, :linkedId, :now, 'System', 0, false) on conflict do nothing")
                .param("userId", userId)
                .param("linkedId", linkedId)
                .param("now", now)
                .update();
        }

        jdbc.sql("update matchforecast.users set updated_at = :now where id = :id").param("id", userId).param("now", now).update();
    }

    /**
     * Kullanıcının iptal edilmemiş tüm refresh token'larını iptal eder.
     */
    private void revokeSessions(int userId) {
        jdbc.sql("update matchforecast.refresh_tokens set revoked_at = :now where user_id = :userId and revoked_at is null")
            .param("userId", userId)
            .param("now", now())
            .update();
    }

    /**
     * Kullanıcılara rol, grup ve etkin yetkiler eklenir (tek seferde).
     */
    private List<UserView> withAccess(List<UserView> users) {
        if (users.isEmpty()) {
            return users;
        }

        List<Integer> ids = users.stream().map(UserView::id).toList();
        Map<Integer, List<String>> roles = names("""
            select ur.user_id, r.name from matchforecast.user_roles ur join matchforecast.roles r on r.id = ur.role_id
            where ur.user_id in (:ids) order by r.name
            """, ids);
        Map<Integer, List<String>> groups = names("""
            select ug.user_id, g.name from matchforecast.user_groups ug join matchforecast.groups g on g.id = ug.group_id
            where ug.user_id in (:ids) order by g.name
            """, ids);
        Map<Integer, List<String>> access = permissions.forUsers(ids);

        return users.stream().map(u -> new UserView(u.id(), u.userName(), u.email(), u.displayName(), u.isActive(), u.emailConfirmed(),
            u.createdAt(), u.updatedAt(), u.lastLoginAt(), roles.getOrDefault(u.id(), List.of()), groups.getOrDefault(u.id(), List.of()),
            access.getOrDefault(u.id(), List.of()), u.isDeleted())).toList();
    }

    private Map<Integer, List<String>> names(String sql, List<Integer> ids) {
        Map<Integer, List<String>> map = new HashMap<>();
        jdbc.sql(sql).param("ids", ids)
            .query((rs, row) -> Map.entry(rs.getInt(1), rs.getString(2)))
            .list()
            .forEach(row -> map.computeIfAbsent(row.getKey(), id -> new ArrayList<>()).add(row.getValue()));

        return map;
    }

    private boolean exists(String column, String value) {
        return jdbc.sql("select count(*) from matchforecast.users where " + column + " = :value").param("value", value).query(Long.class).single() > 0;
    }

    private boolean userExists(int id) {
        return jdbc.sql("select count(*) from matchforecast.users where id = :id").param("id", id).query(Long.class).single() > 0;
    }

    private long count(String table, Set<Integer> ids) {
        if (ids.isEmpty()) {
            return 0;
        }

        return jdbc.sql("select count(*) from matchforecast." + table + " where id in (:ids)").param("ids", ids).query(Long.class).single();
    }

    private OffsetDateTime now() {
        return OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
    }

    private static AdminResult emailTaken() {
        return AdminResult.conflict(Lang.t("Bu e-posta adresi kullanılıyor.", "This e-mail address is already in use."));
    }

    /**
     * @param value Kullanıcı adı ya da e-posta
     * @return Boşluksuz, küçük harf ("Azat@x.com" ile "azat@x.com" iki ayrı kayıt olmasın)
     */
    static String normalize(String value) {
        return value.strip().toLowerCase(Locale.ROOT);
    }

    private static UserView row(ResultSet rs, int row) throws SQLException {
        return new UserView(rs.getInt("id"), rs.getString("user_name"), rs.getString("email"), rs.getString("display_name"),
            rs.getBoolean("is_active"), rs.getBoolean("email_confirmed"), istanbul(rs, "created_at"), istanbul(rs, "updated_at"),
            istanbul(rs, "last_login_at"), List.of(), List.of(), List.of(), rs.getBoolean("is_deleted"));
    }

    private static OffsetDateTime istanbul(ResultSet rs, String column) throws SQLException {
        OffsetDateTime value = rs.getObject(column, OffsetDateTime.class);

        return value == null ? null : value.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime();
    }
}