package com.matchforecast.backendv2.admin;

import java.util.Collection;
import java.util.List;

import com.matchforecast.backendv2.web.Lang;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * Sistemi yöneticisiz bırakacak değişiklikleri yakalar (kullanıcı, rol ve grup uçları ortak kullanır); v1'deki AdminGuard.
 * "Admin" = Admin rolü doğrudan verilmiş VEYA Admin rolü veren bir grubun üyesi.
 * Çağıran, değişiklik sonrası Admin'liğini kaybedecek kullanıcıları hesaplar; checkLoss karar verir:
 * - İsteği yapan kişi kaybedenler arasındaysa (kendi Admin'liğini kaldırıyor) => reddedilir.
 * - Değişiklikten sonra hiç aktif Admin kalmıyorsa => reddedilir.
 */
@Component
public class AdminGuard {

    public static final String ADMIN_ROLE = "Admin";

    // Kullanıcı (u) Admin mi: doğrudan rol ya da Admin rolü veren grup.
    static final String IS_ADMIN = """
        (exists (select 1 from matchforecast.user_roles ur join matchforecast.roles r on r.id = ur.role_id
                 where ur.user_id = u.id and r.name = 'Admin')
         or exists (select 1 from matchforecast.user_groups ug
                    join matchforecast.group_roles gr on gr.group_id = ug.group_id
                    join matchforecast.roles r on r.id = gr.role_id
                    where ug.user_id = u.id and r.name = 'Admin'))
        """;

    private final JdbcClient jdbc;

    /**
     * @param jdbc JDBC istemcisi
     */
    public AdminGuard(JdbcClient jdbc) {
        this.jdbc = jdbc;
    }

    /**
     * @return Kendi Admin'liğini kaldırma hatası
     */
    public static String selfLossMessage() {
        return Lang.t("Kendi Admin yetkinizi kaldıramazsınız.", "You cannot remove your own Admin access.");
    }

    /**
     * @return Son Admin hatası
     */
    public static String lastAdminMessage() {
        return Lang.t("Sistemde en az bir aktif Admin kalmalı.", "At least one active Admin must remain.");
    }

    /**
     * @param userId Kullanıcı id
     * @return Admin ise true
     */
    public boolean isAdmin(int userId) {
        return jdbc.sql("select count(*) from matchforecast.users u where u.id = :id and " + IS_ADMIN)
            .param("id", userId)
            .query(Long.class)
            .single() > 0;
    }

    /**
     * @param groupIds Gruplar
     * @return En az biri Admin rolü veriyorsa true
     */
    public boolean anyGroupGrantsAdmin(Collection<Integer> groupIds) {
        if (groupIds.isEmpty()) {
            return false;
        }

        return jdbc.sql("""
                select count(*) from matchforecast.group_roles gr join matchforecast.roles r on r.id = gr.role_id
                where gr.group_id in (:groupIds) and r.name = 'Admin'
                """)
            .param("groupIds", groupIds)
            .query(Long.class)
            .single() > 0;
    }

    /**
     * Admin'liği yalnızca bu gruptan gelen kullanıcılar (doğrudan Admin rolü veya Admin veren başka grubu olmayanlar).
     * Grup silinir / Admin rolünü kaybeder / üyeler çıkarılırsa bunlar Admin'liği kaybeder.
     *
     * @param groupId Grup
     * @param among Verilirse yalnızca bu kullanıcılar arasından; null ise tüm üyeler
     * @return Kullanıcı id'leri
     */
    public List<Integer> adminsOnlyViaGroup(int groupId, Collection<Integer> among) {
        if (!anyGroupGrantsAdmin(List.of(groupId)) || (among != null && among.isEmpty())) {
            return List.of();
        }

        String sql = """
            select u.id from matchforecast.users u
            where exists (select 1 from matchforecast.user_groups ug where ug.user_id = u.id and ug.group_id = :groupId)
              and not exists (select 1 from matchforecast.user_roles ur join matchforecast.roles r on r.id = ur.role_id
                              where ur.user_id = u.id and r.name = 'Admin')
              and not exists (select 1 from matchforecast.user_groups ug
                              join matchforecast.group_roles gr on gr.group_id = ug.group_id
                              join matchforecast.roles r on r.id = gr.role_id
                              where ug.user_id = u.id and ug.group_id <> :groupId and r.name = 'Admin')
            """ + (among == null ? "" : " and u.id in (:among)");
        JdbcClient.StatementSpec spec = jdbc.sql(sql).param("groupId", groupId);
        if (among != null) {
            spec = spec.param("among", among);
        }

        return spec.query(Integer.class).list();
    }

    /**
     * @param losing Değişiklikle Admin'liğini kaybedecek kullanıcılar
     * @param currentUserId İsteği yapan kullanıcı; bilinmiyorsa null
     * @return Değişiklik yapılabilirse null; değilse kullanıcıya gösterilecek hata metni (400)
     */
    public String checkLoss(Collection<Integer> losing, Integer currentUserId) {
        if (losing.isEmpty()) {
            return null;
        }

        if (currentUserId != null && losing.contains(currentUserId)) {
            return selfLossMessage();
        }

        long remaining = jdbc.sql("select count(*) from matchforecast.users u where u.is_active and not u.is_deleted and u.id not in (:losing) and "
                + IS_ADMIN)
            .param("losing", losing)
            .query(Long.class)
            .single();

        return remaining > 0 ? null : lastAdminMessage();
    }
}