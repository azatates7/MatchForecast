package com.matchforecast.backendv2.models.response.admin;

/**
 * @param deletedKeys Silinen anahtar sayısı
 */
public record CacheClearResponse(long deletedKeys) {
}
