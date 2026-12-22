package com.matchforecast.backendv2.models.request.admin;

/**
 * @param name Ad (en fazla 50)
 * @param description Açıklama (en fazla 250)
 */
public record RoleRequest(String name, String description) {
}
