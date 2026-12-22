package com.matchforecast.backendv2.models.request.admin;

/**
 * Yeni yetki; v1'deki CreatePermissionRequest. Güncellemede (UpdatePermissionRequest) key null ise anahtar değişmez.
 *
 * @param key Anahtar ("alan.işlem", en fazla 100)
 * @param name Ad (en fazla 100)
 * @param nameEn İngilizce ad (en fazla 100)
 * @param description Açıklama (en fazla 500)
 */
public record PermissionRequest(String key, String name, String nameEn, String description) {
}
