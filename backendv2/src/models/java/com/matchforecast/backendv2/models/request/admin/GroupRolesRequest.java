package com.matchforecast.backendv2.models.request.admin;

import java.util.List;

/**
 * @param roleIds Rollerin tamamı; boş liste tüm rolleri kaldırır
 */
public record GroupRolesRequest(List<Integer> roleIds) {
}
