package com.matchforecast.backendv2.models.response.admin;

import java.math.BigDecimal;
import java.time.LocalDate;

/**
 * @param date Gün
 * @param purpose Tür
 * @param provider Sağlayıcı
 * @param model Model
 * @param calls Çağrı
 * @param failures Başarısız
 * @param inputTokens Girdi token
 * @param outputTokens Çıktı token
 * @param searchQueries Arama sorgusu
 * @param estimatedCostUsd Tahmini maliyet
 * @param fixtures Maç sayısı; tahminde maç yalnızca son tahmininin satırında sayılır
 */
public record AiUsageDaily(LocalDate date, String purpose, String provider, String model, int calls, int failures, long inputTokens,
                           long outputTokens, int searchQueries, BigDecimal estimatedCostUsd, int fixtures) {
}
