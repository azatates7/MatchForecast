package com.matchforecast.backendv2.config;

import java.math.BigDecimal;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * V1 ile ortak AI ayarları (matchforecast.ai.*), v1'deki Ai:* değerleri; anahtar ve fiyatlar v1'in app_settings satırlarından gelir.
 * V2 şimdilik yalnızca Gemini'yi destekler.
 *
 * @param maxTokens En fazla çıktı token'ı
 * @param dailyCallLimit Günlük toplam AI çağrısı sınırı (araştırma + tahmin + ikinci yarı, başarısızlar dahil); 0 = sınırsız
 * @param gemini Gemini ayarları
 */
@ConfigurationProperties("matchforecast.ai")
public record AiProperties(int maxTokens, int dailyCallLimit, Gemini gemini) {

    /**
     * @param baseUrl API adresi (".../v1beta/")
     * @param apiKey API anahtarı (x-goog-api-key)
     * @param model Model adı
     * @param thinkingLevel Düşünme seviyesi (minimal / low / medium / high); boşsa modelin varsayılanı
     * @param inputPricePer1M 1M girdi token'ı fiyatı (USD)
     * @param outputPricePer1M 1M çıktı token'ı fiyatı (USD)
     */
    public record Gemini(String baseUrl, String apiKey, String model, String thinkingLevel, BigDecimal inputPricePer1M,
                         BigDecimal outputPricePer1M) {
    }
}