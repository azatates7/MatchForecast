package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;

/**
 * Popüler takım; v1'deki PopularTeamResponse.
 *
 * @param teamId API-Football takım numarası
 * @param name Takım adı
 * @param createdAt Ekleme zamanı (İstanbul ofsetiyle)
 * @param createdBy Ekleyen
 */
public record PopularTeamResponse(int teamId, String name, OffsetDateTime createdAt, String createdBy) {
}
