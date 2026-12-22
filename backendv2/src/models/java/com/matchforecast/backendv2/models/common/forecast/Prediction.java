package com.matchforecast.backendv2.models.common.forecast;

import com.matchforecast.backendv2.models.common.LocalizedText;

/**
 * Tahmin listesindeki bir seçenek.
 *
 * @param rank Sıra (1'den başlar)
 * @param label Ekrandaki adı ("MS 1")
 * @param market Pazar adı (sonuçlandırmada kullanılır)
 * @param selection Seçim adı (sonuçlandırmada kullanılır)
 * @param confidence Hesaplanan gerçekleşme olasılığı (%); modelin verdiği bir puan değildir
 * @param reasoning Gerekçe
 * @param rawConfidence Kalibrasyondan önceki olasılık (%); kalibrasyon uygulanmadıysa null
 */
public record Prediction(int rank, LocalizedText label, String market, String selection, int confidence, LocalizedText reasoning,
                         Integer rawConfidence) {
}
