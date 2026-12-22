package com.matchforecast.backendv2.models.request.admin;

/**
 * V1'deki PopularTeamRequest.
 *
 * @param teamId API-Football takım numarası
 * @param name Takım adı
 */
public record PopularTeamRequest(int teamId, String name) {
}
