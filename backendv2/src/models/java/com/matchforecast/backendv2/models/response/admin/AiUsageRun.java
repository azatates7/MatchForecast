package com.matchforecast.backendv2.models.response.admin;

import java.math.BigDecimal;
import java.time.OffsetDateTime;

/**
 * Art arda yapılan AI çağrılarının tek satırı; v1'deki AiUsageRunResponse.
 *
 * @param start İlk çağrının başladığı an (İstanbul ofsetli)
 * @param end Son çağrının bittiği an
 * @param purpose Tür
 * @param provider Sağlayıcı
 * @param model Model
 * @param calls Çağrı sayısı (1: tekil)
 * @param failures Başarısız çağrı
 * @param fixtures Maç sayısı; tahminde maç yalnızca son tahmininin satırında sayılır
 * @param inputTokens Girdi token
 * @param outputTokens Çıktı token
 * @param searchQueries Arama sorgusu
 * @param estimatedCostUsd Tahmini maliyet
 * @param elapsedMs End − Start (ms)
 */
public record AiUsageRun(OffsetDateTime start, OffsetDateTime end, String purpose, String provider, String model, int calls, int failures,
                         int fixtures, long inputTokens, long outputTokens, int searchQueries, BigDecimal estimatedCostUsd, int elapsedMs) {
}
