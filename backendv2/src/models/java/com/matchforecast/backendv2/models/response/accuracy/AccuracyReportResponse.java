package com.matchforecast.backendv2.models.response.accuracy;

import java.time.LocalDate;
import java.util.List;

/**
 * @param from Dönemin ilk günü
 * @param to Dönemin son günü
 * @param totals Toplamlar
 * @param calibration Güven aralıklarına göre isabet
 * @param markets Tahmin türüne göre (çoktan aza)
 * @param byAbsences Eksik oyuncu raporlu / raporsuz tahminler
 * @param recent Son değerlendirilen maçlar (en yeni önce)
 * @param daily Gün gün seçilmiş tahmin isabeti
 * @param sources Model / piyasa / harman Brier karşılaştırması
 * @param versions Tahmin sürümüne göre
 */
public record AccuracyReportResponse(LocalDate from, LocalDate to, AccuracyTotals totals, List<AccuracyBucket> calibration,
                                     List<AccuracyMarket> markets, List<AccuracyGroup> byAbsences, List<AccuracyMatch> recent,
                                     List<AccuracyDay> daily, List<AccuracySource> sources, List<AccuracyVersion> versions) {
}
