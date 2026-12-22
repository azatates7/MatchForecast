package com.matchforecast.backendv2.models.request.admin;

/**
 * @param value Yeni değer (en fazla 4000); null ise mevcut değer korunur
 * @param isEncrypted Şifreli saklansın mı
 * @param description Açıklama (en fazla 500)
 */
public record UpdateAppSettingRequest(String value, boolean isEncrypted, String description) {
}
