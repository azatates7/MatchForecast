package com.matchforecast.backendv2.models.response.accuracy;

/**
 * Giriş ekranının sol bölümü; v1'deki LoginShowcaseResponse.
 *
 * @param days Dönem
 * @param picks Seçilmiş tahmin
 * @param pickHitRate İsabet; örnek azsa null (kart gösterilmez)
 * @param lastMatch Son değerlendirilen maç ve tahmininin sonucu; yoksa null
 */
public record LoginShowcaseResponse(int days, int picks, Double pickHitRate, LoginShowcaseMatch lastMatch) {
}
