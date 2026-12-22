package com.matchforecast.backendv2.models.request.admin;

import java.util.List;

/**
 * @param groupIds Grupların tamamı (listede olmayanlardan çıkarılır)
 */
public record UserGroupsRequest(List<Integer> groupIds) {
}
