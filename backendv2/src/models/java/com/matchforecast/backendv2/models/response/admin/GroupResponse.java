package com.matchforecast.backendv2.models.response.admin;

import java.util.List;

/**
 * Grup; v1'deki GroupResponse.
 *
 * @param id Grup id
 * @param name Ad
 * @param description Açıklama
 * @param roleIds Grubun rolleri
 * @param memberIds Üyeler
 */
public record GroupResponse(int id, String name, String description, List<Integer> roleIds, List<Integer> memberIds) {
}
