package com.matchforecast.backendv2.models.response.admin;

import java.time.LocalDate;
import java.util.List;

/**
 * @param from Dönemin ilk günü
 * @param to Dönemin son günü (bugün)
 * @param totals Dönem toplamları
 * @param daily Güne, türe, sağlayıcıya ve modele göre (yeniden eskiye)
 * @param searchMonth Bu ayın arama sayacı
 * @param apiFootball API-Football kotası; henüz istek yapılmadıysa null
 * @param apiFootballRequests API-Football istek özeti
 * @param runs Zaman aralıklı çalışmalar (en yeni önce)
 */
public record AiUsageReportResponse(LocalDate from, LocalDate to, AiUsageTotals totals, List<AiUsageDaily> daily, AiUsageSearchMonth searchMonth,
                                    ApiFootballQuota apiFootball, ApiFootballRequests apiFootballRequests, List<AiUsageRun> runs) {
}
