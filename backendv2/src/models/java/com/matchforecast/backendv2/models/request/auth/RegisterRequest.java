package com.matchforecast.backendv2.models.request.auth;

/**
 * V1'deki RegisterRequest; alan adları aynı.
 *
 * @param userName Kullanıcı adı
 * @param email E-posta
 * @param password Şifre
 * @param displayName Görünen ad (isteğe bağlı)
 */
public record RegisterRequest(String userName, String email, String password, String displayName) {
}
