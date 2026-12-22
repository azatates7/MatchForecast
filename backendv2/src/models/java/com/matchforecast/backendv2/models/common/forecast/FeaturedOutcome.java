package com.matchforecast.backendv2.models.common.forecast;

/**
 * Kart: hazır tahminin maç sonucu olasılıkları (%). Maç bilgisi (takımlar, saat, skor, lig) frontend'deki maç listesinden alınır.
 *
 * @param fixtureId Maç numarası
 * @param home Ev sahibi kazanır (%)
 * @param draw Beraberlik (%)
 * @param away Deplasman kazanır (%)
 * @param broadcast Türkiye'deki yayıncı kanal; bulunamadıysa null
 * @param importance Maç büyüklüğü puanı (FeaturedImportance; büyük olan önce gösterilir)
 * @param popular Maçta popüler takımlardan biri var; kartlarda büyüklükten önce gelir
 * @param withLineups Tahmin resmi 11'lerle üretildi
 * @param topPick Tahmin listesinin ilki; tahmin yoksa null
 * @param likelyScore En olası maç sonu skoru ("2-1"); eski kayıtta null
 */
public record FeaturedOutcome(int fixtureId, int home, int draw, int away, String broadcast, int importance, boolean popular, boolean withLineups,
                              FeaturedPick topPick, String likelyScore) {
}
