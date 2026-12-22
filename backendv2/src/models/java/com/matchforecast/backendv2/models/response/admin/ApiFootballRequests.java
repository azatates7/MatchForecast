package com.matchforecast.backendv2.models.response.admin;

import java.util.List;

/**
 * @param requests İstek
 * @param failures Başarısız
 * @param averageDurationMs Ortalama süre
 * @param endpoints Uç noktaya göre (çoktan aza)
 * @param daily Güne göre (yeniden eskiye)
 * @param recent Son istekler (en çok 50)
 */
public record ApiFootballRequests(int requests, int failures, int averageDurationMs, List<ApiFootballEndpoint> endpoints,
                                  List<ApiFootballRequestDay> daily, List<ApiFootballRequestEntry> recent) {
}
