package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;
import java.util.UUID;

/**
 * Ayar; v1'deki AppSettingResponse. Zamanlar İstanbul saatiyle.
 *
 * @param id Ayar id
 * @param key Anahtar (ör. "Jwt:SecretKey")
 * @param value Değer; şifreliyse maske (reveal hariç)
 * @param isEncrypted Şifreli mi
 * @param description Açıklama
 * @param targetProject Hedef proje (ör. MatchForecast.Api)
 * @param environment Ortam (Production / Development)
 * @param createdAt Oluşturulma
 * @param updatedAt Son değişiklik
 * @param updatedBy Son değiştiren
 */
public record AppSettingResponse(UUID id, String key, String value, boolean isEncrypted, String description, String targetProject, String environment,
                                 OffsetDateTime createdAt, OffsetDateTime updatedAt, String updatedBy) {
}
