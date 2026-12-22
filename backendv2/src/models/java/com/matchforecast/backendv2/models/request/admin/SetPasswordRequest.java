package com.matchforecast.backendv2.models.request.admin;

/**
 * @param password Yeni şifre (8-128)
 */
public record SetPasswordRequest(String password) {
}
