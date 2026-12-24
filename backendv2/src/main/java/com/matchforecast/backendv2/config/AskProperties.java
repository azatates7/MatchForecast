package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * "Bana Sor" sohbetinin ayarları (matchforecast.ask.*), v1'deki Ask:* değerleri.
 *
 * @param enabled Sohbet açık mı; kapalıyken 503 döner
 * @param dailyCallLimit Sohbetin günlük AI çağrı sınırı (Ai__DailyCallLimit'ten ayrı); 0 = sınırsız
 * @param cacheMinutes Aynı soru ve aynı kayıtlar için cevabın saklanma süresi (dakika)
 * @param thinkingLevel Yalnızca sohbetin düşünme seviyesi; cevap hazır kayıtlardan yazıldığı için en düşüğü. Boşsa Ai__Gemini__ThinkingLevel
 */
@ConfigurationProperties("matchforecast.ask")
public record AskProperties(boolean enabled, int dailyCallLimit, int cacheMinutes, String thinkingLevel) {
}
