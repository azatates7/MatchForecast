package com.matchforecast.backendv2.models.request.admin;

/**
 * @param name Ad (en fazla 100)
 * @param description Açıklama (en fazla 250)
 */
public record GroupRequest(String name, String description) {
}
