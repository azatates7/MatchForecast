package com.matchforecast.backendv2.models.response.admin;

import java.time.OffsetDateTime;

/**
 * @param limit Günlük istek hakkı
 * @param remaining Kalan
 * @param updatedAt Son okunduğu an
 */
public record ApiFootballQuota(int limit, int remaining, OffsetDateTime updatedAt) {
}
