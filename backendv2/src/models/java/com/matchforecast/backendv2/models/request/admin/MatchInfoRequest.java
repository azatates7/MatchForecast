package com.matchforecast.backendv2.models.request.admin;

/**
 * @param broadcast Yayıncı kanalı (en fazla 100); boşsa düzeltme kaldırılır
 */
public record MatchInfoRequest(String broadcast) {
}
