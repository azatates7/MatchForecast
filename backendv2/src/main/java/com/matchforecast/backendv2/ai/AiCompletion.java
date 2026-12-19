package com.matchforecast.backendv2.ai;

/**
 * Modelin cevabı ve sağlayıcının bildirdiği token sayıları (bildirmezse null); v1'deki AiCompletion.
 * Çıktı token'ı düşünme (thinking) token'larını da içerir: sağlayıcılar onları çıktı olarak faturalar.
 *
 * @param text Cevap metni
 * @param inputTokens Girdi token'ı
 * @param outputTokens Çıktı token'ı (düşünme dahil)
 */
public record AiCompletion(String text, Integer inputTokens, Integer outputTokens) {
}