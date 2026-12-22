package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki ResetPasswordRequest; alan adları aynı (token, password).
 *
 * @param token E-postadaki bağlantının token'ı
 * @param password Yeni şifre
 */
public record ResetPasswordRequest(String token, String password) {
}
