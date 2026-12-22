package com.matchforecast.backendv2.models.request.admin;

/**
 * @param email E-posta
 * @param displayName Görünen ad
 * @param isActive Aktif mi
 */
public record UpdateUserRequest(String email, String displayName, boolean isActive) {
}
