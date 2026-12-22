package com.matchforecast.backendv2.forecasts.engine;

import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.accuracy.AccuracyReport.SettledPick;
import com.matchforecast.backendv2.config.ForecastProperties;

/**
 * Tahmin türü ve 10 puanlık güven aralığına göre geçmiş isabetten olasılık düzeltmesi; v1'deki ForecastCalibration ile aynı kurallar.
 * Ör. "Toplam gol alt/üst" için %70–79 dediklerimiz (ortalama %74) %78 tuttuysa bu aralıktaki seçenekler yukarı çekilir.
 * - Öğrenme kalibrasyondan önceki olasılıkla yapılır (rawConfidence; eski kayıtlarda gösterilen güven).
 * - Az örnekli aralık düzeltilmez (calibrationMinSamples); düzeltme örnek sayısıyla büyür: fark × n / (n + calibrationStrength).
 * - Düzeltme en fazla calibrationMaxShift puandır; sonuç 1–99 arasında kalır.
 * - Yalnızca seçim ve gösterilen tahmin yüzdesi düzeltilir; λ'lar, skor tablosu ve maç istatistikleri model değeridir.
 */
public final class ForecastCalibration {

    /**
     * Düzeltme uygulamayan kalibrasyon.
     */
    public static final ForecastCalibration EMPTY = new ForecastCalibration(Map.of());

    private final Map<Key, Double> shifts;

    /**
     * @param market Tahmin türü
     * @param bucket Aralığın alt sınırı (70 = %70–79)
     */
    private record Key(String market, int bucket) {
    }

    private ForecastCalibration(Map<Key, Double> shifts) {
        this.shifts = shifts;
    }

    /**
     * Geçmiş tahminlerden düzeltme tablosunu kurar.
     *
     * @param picks Sonucu belli seçilmiş tahminler
     * @param options Kalibrasyon ayarları
     * @return Kalibrasyon
     */
    public static ForecastCalibration build(List<SettledPick> picks, ForecastProperties options) {
        Map<Key, List<SettledPick>> groups = picks.stream()
            .collect(Collectors.groupingBy(pick -> new Key(pick.market(), bucket(pick.rawConfidence()))));
        Map<Key, Double> shifts = new HashMap<>();
        groups.forEach((key, group) -> {
            int count = group.size();
            if (count < Math.max(1, options.calibrationMinSamples())) {
                return;
            }

            double hitRate = group.stream().filter(SettledPick::hit).count() * 100.0 / count;
            double gap = hitRate - group.stream().mapToInt(SettledPick::rawConfidence).average().orElse(0);
            double shift = gap * count / (count + Math.max(0, options.calibrationStrength()));
            shifts.put(key, Math.max(-options.calibrationMaxShift(), Math.min(options.calibrationMaxShift(), shift)));
        });

        return new ForecastCalibration(shifts);
    }

    /**
     * Olasılığı düzeltir.
     *
     * @param market Tahmin türü
     * @param percent Model olasılığı (0–100)
     * @return Düzeltilmiş olasılık; tabloda yoksa aynısı
     */
    public int apply(String market, int percent) {
        Double shift = shifts.get(new Key(market, bucket(percent)));

        return shift == null ? percent : Math.max(1, Math.min(99, (int) Math.rint(percent + shift)));
    }

    /**
     * @return Düzeltme uygulanan aralık sayısı
     */
    public int count() {
        return shifts.size();
    }

    private static int bucket(int percent) {
        return Math.max(0, Math.min(99, percent)) / 10 * 10;
    }
}
