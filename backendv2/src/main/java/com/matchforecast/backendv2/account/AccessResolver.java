package com.matchforecast.backendv2.account;

import java.util.ArrayList;
import java.util.List;
import java.util.Optional;
import java.util.TreeSet;

import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * Kullanıcının etkin rol ve yetkileri; v1'deki AuthService.IssueTokensAsync ve PermissionResolver ile aynı kural.
 * Roller: doğrudan verilenler + üyesi olduğu grupların rolleri.
 * Yetkiler: bu rollerin yetkileri; Admin (doğrudan veya grup üzerinden) tablodaki tüm yetkilere sahiptir.
 * V1 bu sorgularda is_deleted / status kolonlarına bakmaz; burada da bakılmaz.
 */
@Service
public class AccessResolver {

    public static final String ADMIN_ROLE = "Admin";
    public static final String GUEST_ROLE = "Guest";

    private static final String ROLES_SQL = """
        select r.name from matchforecast.roles r
        where exists (select 1 from matchforecast.user_roles ur where ur.role_id = r.id and ur.user_id = :userId)
           or exists (select 1 from matchforecast.group_roles gr
                      join matchforecast.user_groups ug on ug.group_id = gr.group_id
                      where gr.role_id = r.id and ug.user_id = :userId)
        """;

    private static final String PERMISSIONS_SQL = """
        select p.key from matchforecast.user_roles ur
        join matchforecast.role_permissions rp on rp.role_id = ur.role_id
        join matchforecast.permissions p on p.id = rp.permission_id
        where ur.user_id = :userId
        union
        select p.key from matchforecast.user_groups ug
        join matchforecast.group_roles gr on gr.group_id = ug.group_id
        join matchforecast.role_permissions rp on rp.role_id = gr.role_id
        join matchforecast.permissions p on p.id = rp.permission_id
        where ug.user_id = :userId
        """;

    private final JdbcClient jdbc;

    /**
     * @param jdbc Spring'in JDBC istemcisi (JPA ile aynı bağlantı havuzu)
     */
    public AccessResolver(JdbcClient jdbc) {
        this.jdbc = jdbc;
    }

    /**
     * Kullanıcının etkin rol adları.
     *
     * @param userId Kullanıcı id
     * @return Rol adları (sıralı)
     */
    public List<String> roles(int userId) {
        return sorted(jdbc.sql(ROLES_SQL).param("userId", userId).query(String.class).list());
    }

    /**
     * Kullanıcının etkin yetki anahtarları; Admin ise tablodaki tüm yetkiler.
     * V1'deki gibi tekrarsız ve ordinal sıralı.
     *
     * @param userId Kullanıcı id
     * @param roles Kullanıcının etkin rolleri (roles(userId) sonucu)
     * @return Yetki anahtarları
     */
    public List<String> permissions(int userId, List<String> roles) {
        if (roles.contains(ADMIN_ROLE)) {
            return sorted(jdbc.sql("select key from matchforecast.permissions").query(String.class).list());
        }

        return sorted(jdbc.sql(PERMISSIONS_SQL).param("userId", userId).query(String.class).list());
    }

    /**
     * Kullanıcıya rol doğrudan (grup üzerinden değil) verilmiş mi; v1 misafir kontrolünde yalnızca doğrudan rollere bakar.
     *
     * @param userId Kullanıcı id
     * @param roleName Rol adı
     * @return Doğrudan verilmişse true
     */
    public boolean hasDirectRole(int userId, String roleName) {
        return jdbc.sql("""
                select count(*) from matchforecast.user_roles ur
                join matchforecast.roles r on r.id = ur.role_id
                where ur.user_id = :userId and r.name = :roleName
                """)
            .param("userId", userId)
            .param("roleName", roleName)
            .query(Long.class)
            .single() > 0;
    }

    /**
     * Misafir hesabı: Guest rolü doğrudan verilmiş, aktif ve silinmemiş ilk kullanıcı; v1'deki FindGuestQuery.
     * Hesabı v1 oluşturur (GuestUserBootstrapper, Guest__UserName / Guest__Email); yoksa misafir girişi kapalıdır.
     *
     * @return Kullanıcı id; yoksa boş
     */
    public Optional<Integer> guestUserId() {
        return jdbc.sql("""
                select u.id from matchforecast.users u
                where u.is_active and not u.is_deleted
                  and exists (select 1 from matchforecast.user_roles ur join matchforecast.roles r on r.id = ur.role_id
                              where ur.user_id = u.id and r.name = :roleName)
                order by u.id
                limit 1
                """)
            .param("roleName", GUEST_ROLE)
            .query(Integer.class)
            .optional();
    }

    /**
     * Tekrarları atıp ordinal (karakter kodu) sırasına dizer; .NET'teki StringComparer.Ordinal ile aynı sonuç.
     *
     * @param values Değerler
     * @return Sıralı liste
     */
    private static List<String> sorted(List<String> values) {
        return new ArrayList<>(new TreeSet<>(values));
    }
}