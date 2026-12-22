package com.matchforecast.backendv2.models.request.admin;

import java.util.List;

/**
 * @param permissionIds Yetkilerin tamamı; boş liste tüm yetkileri kaldırır
 */
public record RolePermissionsRequest(List<Integer> permissionIds) {
}
