package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * API-Football ayarları (matchforecast.api-football.*), v1'deki OddsProvider:* değerleri; anahtar da v1 ile aynı.
 *
 * @param baseUrl API adresi
 * @param apiKey API anahtarı (x-apisports-key)
 * @param timezone Fikstür saatlerinin istendiği saat dilimi
 * @param gatewayUrl V1'in futbol verisi adresi (kaynak seçimi v1'dedir); boşsa doğrudan API-Football kullanılır
 * @param cacheMinutes Bitmiş maç ve uzak tarihteki listeler için önbellek süresi (dakika)
 */
@ConfigurationProperties("matchforecast.api-football")
public record ApiFootballProperties(String baseUrl, String apiKey, String timezone, String gatewayUrl, int cacheMinutes) {
}