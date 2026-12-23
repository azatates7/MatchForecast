package com.matchforecast.backendv2.models.response.admin;

import java.math.BigDecimal;

/**
 * @param calls Çağrı
 * @param failures Başarısız
 * @param inputTokens Girdi token
 * @param outputTokens Çıktı token
 * @param estimatedCostUsd Tahmini maliyet
 * @param averageDurationMs Ortalama süre
 * @param searchQueries Arama sorgusu
 * @param forecastFixtures Tahmini üretilen maç; aynı maçın birkaç tahmini tek sayılır
 */
public record AiUsageTotals(int calls, int failures, long inputTokens, long outputTokens, BigDecimal estimatedCostUsd, int averageDurationMs,
                            int searchQueries, int forecastFixtures) {
}
