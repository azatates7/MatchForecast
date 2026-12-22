package com.matchforecast.backendv2.models.response.account;

import java.util.List;

/**
 * DB'den okunan kullanıcı ve etkin yetkileri.
 *
 * @param id Kullanıcı id
 * @param userName Kullanıcı adı
 * @param email E-posta
 * @param active Hesap aktif mi
 * @param twoFactorEnabled İki adımlı doğrulama açık mı
 * @param roles Etkin roller
 * @param permissions Etkin yetkiler
 */
public record AccessResponse(int id, String userName, String email, boolean active, boolean twoFactorEnabled, List<String> roles,
                             List<String> permissions) {
}
