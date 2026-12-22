package com.matchforecast.backendv2.config;

import org.springframework.boot.context.properties.ConfigurationProperties;

/**
 * V2'nin arka plan işlerinin açma / kapama ayarları (matchforecast.jobs.tasks.*).
 * Hepsi kapalı başlar: aynı iş v1'de ve v2'de birlikte çalışmamalı. Bir iş v2'ye geçerken önce v1'de kapatılır, sonra burada açılır.
 * Gece analizinin kendi ayarı vardır: matchforecast.jobs.enabled (JobsV2__Enabled).
 *
 * @param resultSettlement Maç sonuçlarını toplama (JobsV2__ResultSettlement)
 * @param cleanup Süresi dolan token, kilit ve eski işlem kaydı temizliği (JobsV2__Cleanup)
 * @param healthMonitor Bileşen sağlığı izleme ve yönetici e-postası (JobsV2__HealthMonitor)
 * @param preMatch Maç öncesi yenileme (JobsV2__PreMatch)
 * @param halfTime Panelden başlatılan ikinci yarı işi (JobsV2__HalfTime)
 * @param favoriteNotifications Favori maç bildirimleri (JobsV2__FavoriteNotifications)
 * @param transfermarktImport Transfermarkt eşleştirmesini içe aktarma (JobsV2__TransfermarktImport)
 * @param absenceResearch Eksik oyuncu araştırması: Google aramalı Gemini çağrısı (JobsV2__AbsenceResearch); kapalıyken yalnızca v1'in hazır raporu okunur
 * @param fixtureCalendar Haftalık fikstür dosyasını yenileme (JobsV2__FixtureCalendar)
 */
@ConfigurationProperties("matchforecast.jobs.tasks")
public record JobsProperties(boolean resultSettlement, boolean cleanup, boolean healthMonitor, boolean preMatch, boolean halfTime,
                             boolean favoriteNotifications, boolean transfermarktImport, boolean absenceResearch,
                             boolean fixtureCalendar) {
}
