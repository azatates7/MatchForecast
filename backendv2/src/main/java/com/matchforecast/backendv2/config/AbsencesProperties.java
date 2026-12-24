package com.matchforecast.backendv2.config;

import java.math.BigDecimal;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * V1 ile ortak eksik oyuncu araştırması ayarları (matchforecast.absences.*), v1'deki Absences:* değerleri.
 * Aramayı v2'nin yapıp yapmayacağı ayrı ayardır: JobsProperties.absenceResearch.
 *
 * @param enabled Eksik oyuncu raporu açık mı
 * @param model Aramada kullanılan Gemini modeli; boşsa Ai:Gemini:Model
 * @param thinkingLevel Düşünme seviyesi; boşsa modelin varsayılanı
 * @param preliminaryDaysAhead Maç gününden en fazla bu kadar gün önce ön bilgi aranır
 * @param preliminaryCacheHours Ön bilginin önbellek süresi (saat); en geç maç gününün başına kadar
 * @param cacheMinutes Maç günü raporunun önbellek süresi (dakika)
 * @param searchPricePer1K 1000 Google araması fiyatı (USD)
 * @param freeSearchesPerMonth Ayın ücretsiz arama sayısı
 * @param monthlySearchLimit Aylık arama sınırı; 0 = sınırsız
 * @param publishedScores Türk takımlarının büyük maçlarında basının yayımladığı yapay zeka skorları da aranır mı
 */
@ConfigurationProperties("matchforecast.absences")
public record AbsencesProperties(boolean enabled, String model, String thinkingLevel, int preliminaryDaysAhead, int preliminaryCacheHours,
                                 int cacheMinutes, BigDecimal searchPricePer1K, int freeSearchesPerMonth, int monthlySearchLimit,
                                 boolean publishedScores) {
}
