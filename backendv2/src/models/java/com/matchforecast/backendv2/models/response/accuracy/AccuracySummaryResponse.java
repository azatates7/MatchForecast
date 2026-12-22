package com.matchforecast.backendv2.models.response.accuracy;

import java.util.List;

/**
 * Ana sayfa isabet şeridi; v1'deki AccuracySummaryResponse ile aynı alanlar.
 *
 * @param days Dönem (30 gün)
 * @param picks Seçilmiş tahmin
 * @param pickHitRate Seçilmiş tahmin isabeti; örnek azsa null
 * @param markets En çok tahmin yapılan türler (en fazla 5)
 * @param recent Son değerlendirilen maçların ilk sayfası
 * @param daily Son 14 günün günlük isabeti; örnek azsa null
 * @param calibration "%70–79 dediklerimizin %72'si tuttu" aralığı; yoksa null
 * @param resultMatches Değerlendirilen maç
 * @param resultAccuracy Maç sonucu isabeti; maç az ise null
 * @param buckets Güven aralıklarına göre isabet; örnek azsa null
 * @param marketStats Tahmin türüne göre isabet; örnek azsa null
 * @param recentNext Sonraki sayfanın imleci; yoksa null
 */
public record AccuracySummaryResponse(int days, int picks, Double pickHitRate, List<AccuracySummaryMarket> markets, List<AccuracyMatch> recent,
                                      List<AccuracyDay> daily, AccuracyBucket calibration, int resultMatches, Double resultAccuracy,
                                      List<AccuracyBucket> buckets, List<AccuracyMarket> marketStats, String recentNext) {

    /**
     * @param page Son değerlendirilen maçların sayfası
     * @return Listesi değiştirilmiş kopya
     */
    public AccuracySummaryResponse withRecent(AccuracyRecentPageResponse page) {
        return new AccuracySummaryResponse(days, picks, pickHitRate, markets, page.items(), daily, calibration, resultMatches, resultAccuracy, buckets, marketStats,
            page.nextCursor());
    }
}
