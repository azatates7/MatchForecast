package com.matchforecast.backendv2.admin;

import java.util.ArrayList;
import java.util.Collection;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;

import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * Kullanıcıların etkin yetkileri: doğrudan rollerinin ve üyesi oldukları grupların rollerinin yetkileri; v1'deki PermissionResolver.
 * Admin (doğrudan veya grup üzerinden) tablodaki tüm yetkilere sahiptir. Kullanıcı listesi için tek seferde (kullanıcı başına sorgu yok).
 */
@Component
public class PermissionResolver {

    private final JdbcClient jdbc;

    /**
     * @param jdbc JDBC istemcisi
     */
    public PermissionResolver(JdbcClient jdbc) {
        this.jdbc = jdbc;
    }

    /**
     * @param userIds Kullanıcılar
     * @return Her kullanıcı için ordinal sıralı, tekrarsız yetki listesi; yetkisi olmayanlar boş liste alır
     */
    public Map<Integer, List<String>> forUsers(Collection<Integer> userIds) {
        Map<Integer, List<String>> result = new HashMap<>();
        if (userIds.isEmpty()) {
            return result;
        }

        Map<Integer, Set<String>> assigned = new HashMap<>();
        jdbc.sql("""
                select ur.user_id, p.key from matchforecast.user_roles ur
                join matchforecast.role_permissions rp on rp.role_id = ur.role_id
                join matchforecast.permissions p on p.id = rp.permission_id
                where ur.user_id in (:ids)
                union
                select ug.user_id, p.key from matchforecast.user_groups ug
                join matchforecast.group_roles gr on gr.group_id = ug.group_id
                join matchforecast.role_permissions rp on rp.role_id = gr.role_id
                join matchforecast.permissions p on p.id = rp.permission_id
                where ug.user_id in (:ids)
                """)
            .param("ids", userIds)
            .query((rs, row) -> Map.entry(rs.getInt(1), rs.getString(2)))
            .list()
            .forEach(row -> assigned.computeIfAbsent(row.getKey(), id -> new HashSet<>()).add(row.getValue()));

        Set<Integer> admins = new HashSet<>(jdbc.sql("select u.id from matchforecast.users u where u.id in (:ids) and " + AdminGuard.IS_ADMIN)
            .param("ids", userIds)
            .query(Integer.class)
            .list());
        List<String> allKeys = admins.isEmpty() ? List.of() : jdbc.sql("select key from matchforecast.permissions").query(String.class).list();

        for (Integer id : userIds) {
            // TreeSet doğal sırası String.compareTo: .NET'teki StringComparer.Ordinal ile aynı (UTF-16 kod birimi).
            Collection<String> keys = admins.contains(id) ? allKeys : assigned.getOrDefault(id, Set.of());
            result.put(id, new ArrayList<>(new TreeSet<>(keys)));
        }

        return result;
    }
}