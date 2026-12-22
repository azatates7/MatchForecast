package com.matchforecast.backendv2.models.response.admin;

/**
 * Bu ayın (seçilen dönemden bağımsız) Google araması sayacı.
 *
 * @param used Kullanılan
 * @param limit Absences__MonthlySearchLimit (0 = sınırsız)
 * @param freeQuota Absences__FreeSearchesPerMonth (ücretsiz kota)
 */
public record AiUsageSearchMonth(int used, int limit, int freeQuota) {
}
