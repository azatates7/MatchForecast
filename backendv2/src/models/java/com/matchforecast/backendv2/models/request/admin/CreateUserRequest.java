package com.matchforecast.backendv2.models.request.admin;

/**
 * Yeni kullanıcı; v1'deki CreateUserRequest.
 *
 * @param userName Kullanıcı adı (3-50; harf, rakam, nokta, alt çizgi, tire)
 * @param email E-posta
 * @param displayName Görünen ad (en fazla 100)
 * @param password Şifre (8-128)
 */
public record CreateUserRequest(String userName, String email, String displayName, String password) {
}
