package com.matchforecast.backendv2.models.request.admin;

import java.util.List;

/**
 * @param userIds Üyelerin tamamı; boş liste tüm üyeleri çıkarır
 */
public record GroupUsersRequest(List<Integer> userIds) {
}
