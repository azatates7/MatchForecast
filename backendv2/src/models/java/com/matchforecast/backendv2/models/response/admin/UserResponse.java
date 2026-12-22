package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;
import java.util.List;

/**
 * Kullanıcı (şifre hash'i ve 2FA bilgileri olmadan); v1'deki UserResponse. Zamanlar İstanbul saatiyle.
 *
 * @param id Kullanıcı id
 * @param userName Kullanıcı adı
 * @param email E-posta
 * @param displayName Görünen ad
 * @param isActive Aktif mi
 * @param emailConfirmed E-posta doğrulandı mı
 * @param createdAt Oluşturulma
 * @param updatedAt Son değişiklik
 * @param lastLoginAt Son giriş
 * @param roles Doğrudan roller (ada göre)
 * @param groups Gruplar (ada göre)
 * @param permissions Etkin yetkiler (roller + grupların rolleri; Admin'de tümü)
 * @param isDeleted Hesabını silmiş mi
 */
public record UserResponse(int id, String userName, String email, String displayName, boolean isActive, boolean emailConfirmed,
                           OffsetDateTime createdAt, OffsetDateTime updatedAt, OffsetDateTime lastLoginAt, List<String> roles, List<String> groups,
                           List<String> permissions, boolean isDeleted) {
}
