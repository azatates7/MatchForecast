package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki GetTokenRequest; alan adları aynı (username, password).
 *
 * @param username Kullanıcı adı
 * @param password Şifre
 */
public record TokenRequest(String username, String password) {
}
