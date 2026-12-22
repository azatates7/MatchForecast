package com.matchforecast.backendv2.models.response.admin;

/**
 * @param endpoint Uç nokta
 * @param requests İstek
 * @param failures Başarısız
 * @param averageDurationMs Ortalama süre
 */
public record ApiFootballEndpoint(String endpoint, int requests, int failures, int averageDurationMs) {
}
