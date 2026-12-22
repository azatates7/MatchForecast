package com.matchforecast.backendv2.models.response.admin;

import java.util.List;

/**
 * Yetki; v1'deki PermissionResponse.
 *
 * @param id Yetki id
 * @param key Anahtar (ör. users.view)
 * @param name Ad (Türkçe)
 * @param nameEn Ad (İngilizce)
 * @param description Açıklama
 * @param isSystem Sistem yetkisi mi
 * @param roleIds Yetkinin verildiği roller
 */
public record PermissionResponse(int id, String key, String name, String nameEn, String description, boolean isSystem, List<Integer> roleIds) {
}
