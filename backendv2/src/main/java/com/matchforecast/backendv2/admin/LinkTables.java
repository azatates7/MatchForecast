package com.matchforecast.backendv2.admin;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Collection;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

import org.springframework.jdbc.core.simple.JdbcClient;

/**
 * Atama tablolarının (group_roles, user_groups, role_permissions) ortak işlemleri.
 */
final class LinkTables {

    private LinkTables() {
    }

    /**
     * Sahibin atamalarını verilen listeyle değiştirir; yalnızca fark uygulanır: listede olmayanlar silinir, yeniler eklenir (mevcutların atanma zamanı değişmez).
     *
     * @param jdbc JDBC istemcisi
     * @param table Tablo (şemasız)
     * @param ownerColumn Sahip kolonu (ör. group_id)
     * @param ownerId Sahip id
     * @param linkedColumn Atanan kolonu (ör. role_id)
     * @param ids Atananların tamamı
     * @param audited Tabloda created_at / created_by / status / is_deleted var mı (v1'deki BaseEntity; role_permissions'ta yok)
     * @param now Şimdi
     */
    static void replace(JdbcClient jdbc, String table, String ownerColumn, int ownerId, String linkedColumn, Set<Integer> ids, boolean audited,
                        OffsetDateTime now) {
        String keep = ids.isEmpty() ? "" : " and " + linkedColumn + " not in (:ids)";
        JdbcClient.StatementSpec delete = jdbc.sql("delete from matchforecast." + table + " where " + ownerColumn + " = :ownerId" + keep)
            .param("ownerId", ownerId);
        if (!ids.isEmpty()) {
            delete = delete.param("ids", ids);
        }

        delete.update();
        String insert = audited
            ? "insert into matchforecast." + table + " (" + ownerColumn + ", " + linkedColumn + ", created_at, created_by, status, is_deleted)"
              + " values (:ownerId, :linkedId, :now, 'System', 0, false) on conflict do nothing"
            : "insert into matchforecast." + table + " (" + ownerColumn + ", " + linkedColumn + ") values (:ownerId, :linkedId) on conflict do nothing";
        for (Integer linkedId : ids) {
            JdbcClient.StatementSpec spec = jdbc.sql(insert).param("ownerId", ownerId).param("linkedId", linkedId);
            if (audited) {
                spec = spec.param("now", now);
            }

            spec.update();
        }
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param sql İki kolonlu sorgu (sahip, atanan); sıralama sorguda
     * @return Sahibe göre atananlar
     */
    static Map<Integer, List<Integer>> grouped(JdbcClient jdbc, String sql) {
        Map<Integer, List<Integer>> map = new HashMap<>();
        jdbc.sql(sql)
            .query((rs, row) -> Map.entry(rs.getInt(1), rs.getInt(2)))
            .list()
            .forEach(row -> map.computeIfAbsent(row.getKey(), id -> new ArrayList<>()).add(row.getValue()));

        return map;
    }

    /**
     * @param jdbc JDBC istemcisi
     * @param table Tablo (şemasız)
     * @param ids Id'ler
     * @return Tabloda bulunanların sayısı
     */
    static long count(JdbcClient jdbc, String table, Collection<Integer> ids) {
        if (ids.isEmpty()) {
            return 0;
        }

        return jdbc.sql("select count(*) from matchforecast." + table + " where id in (:ids)").param("ids", ids).query(Long.class).single();
    }

    /**
     * Ad büyük / küçük harf gözetmeden alınmış mı (unique index harf duyarlı; "Ekip" ile "ekip" iki ayrı kayıt olmasın).
     *
     * @param jdbc JDBC istemcisi
     * @param table Tablo (şemasız)
     * @param name Ad
     * @param exceptId Hariç tutulan kayıt; yoksa null
     * @return Alınmışsa true
     */
    static boolean nameTaken(JdbcClient jdbc, String table, String name, Integer exceptId) {
        return jdbc.sql("select count(*) from matchforecast." + table + " where lower(name) = lower(:name) and id <> :exceptId")
            .param("name", name)
            .param("exceptId", exceptId == null ? -1 : exceptId)
            .query(Long.class)
            .single() > 0;
    }
}