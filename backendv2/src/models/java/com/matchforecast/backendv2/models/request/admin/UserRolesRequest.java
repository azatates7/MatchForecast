package com.matchforecast.backendv2.models.request.admin;

import java.util.List;

/**
 * @param roleIds Rollerin tamamı (listede olmayanlar kaldırılır)
 */
public record UserRolesRequest(List<Integer> roleIds) {
}
