package com.matchforecast.backendv2.models.response.admin;

import java.util.List;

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
public record RoleResponse(int id, String name, String description, boolean isSystem, boolean hasAllPermissions, List<Integer> permissionIds,
                           int userCount, int groupCount) {
}
