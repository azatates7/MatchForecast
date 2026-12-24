package com.matchforecast.backendv2.security;

import java.util.ArrayList;
import java.util.Collection;
import java.util.List;

import org.springframework.core.convert.converter.Converter;
import org.springframework.security.core.GrantedAuthority;
import org.springframework.security.core.authority.SimpleGrantedAuthority;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * V1'in (.NET JwtTokenService) ürettiği token'daki claim'leri okur.
 * Claim adları v1 ile aynıdır: sub (kullanıcı id), unique_name, role, perm, mfa.
 * .NET tek değerli claim'i string, çok değerliyi dizi yazar; burada ikisi de liste olarak okunur.
 */
public final class V1JwtClaims implements Converter<Jwt, Collection<GrantedAuthority>> {

    public static final String NAME = "unique_name";
    public static final String ROLE = "role";
    public static final String PERMISSION = "perm";
    public static final String TWO_FACTOR = "mfa";
    public static final String ADMIN_ROLE = "Admin";

    /**
     * Token'daki rolleri ROLE_ ve yetkileri PERM_ önekli Spring authority'lerine çevirir.
     *
     * @param jwt Doğrulanmış token
     * @return Kullanıcının authority listesi
     */
    @Override
    public Collection<GrantedAuthority> convert(Jwt jwt) {
        List<GrantedAuthority> authorities = new ArrayList<>();
        roles(jwt).forEach(role -> authorities.add(new SimpleGrantedAuthority("ROLE_" + role)));
        permissions(jwt).forEach(permission -> authorities.add(new SimpleGrantedAuthority("PERM_" + permission)));

        return authorities;
    }

    /**
     * V1'deki PermissionPolicy.HasPermission ile aynı kural.
     * Admin her yetkiye sahiptir ama yalnızca token "mfa" claim'i taşıyorsa (2FA zorunluluğundan önce üretilmiş Admin token'ı hiçbir yetki vermez).
     *
     * @param jwt Doğrulanmış token
     * @param key Yetki anahtarı (ör. "users.manage")
     * @return Yetki varsa true
     */
    public static boolean hasPermission(Jwt jwt, String key) {
        if (roles(jwt).contains(ADMIN_ROLE)) {
            return isAdmin(jwt);
        }

        return permissions(jwt).contains(key);
    }

    /**
     * Kullanıcı 2FA'lı Admin mi; başka role yetki verilerek açılamayacak uçlar için (v1'deki PermissionPolicy.IsAdmin).
     *
     * @param jwt Doğrulanmış token
     * @return Admin rolü ve "mfa" claim'i varsa true
     */
    public static boolean isAdmin(Jwt jwt) {
        return roles(jwt).contains(ADMIN_ROLE) && jwt.hasClaim(TWO_FACTOR);
    }

    /**
     * Token'daki rol adları.
     *
     * @param jwt Doğrulanmış token
     * @return Rol adları; claim yoksa boş liste
     */
    public static List<String> roles(Jwt jwt) {
        return values(jwt, ROLE);
    }

    /**
     * Token'daki yetki anahtarları.
     *
     * @param jwt Doğrulanmış token
     * @return Yetki anahtarları; claim yoksa boş liste
     */
    public static List<String> permissions(Jwt jwt) {
        return values(jwt, PERMISSION);
    }

    /**
     * Claim string ise tek elemanlı, dizi ise tüm elemanlarıyla liste döner.
     *
     * @param jwt Doğrulanmış token
     * @param claim Claim adı
     * @return Claim değerleri; claim yoksa boş liste
     */
    private static List<String> values(Jwt jwt, String claim) {
        Object value = jwt.getClaims().get(claim);
        if (value instanceof String single) {
            return List.of(single);
        } else if (value instanceof Collection<?> many) {
            return many.stream().map(String::valueOf).toList();
        }

        return List.of();
    }
}