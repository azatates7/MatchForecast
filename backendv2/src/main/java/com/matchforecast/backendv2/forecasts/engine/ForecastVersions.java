package com.matchforecast.backendv2.forecasts.engine;

/**
 * Tahmin sürümü (tahmin JSON'unda "version"); v1'deki ForecastVersions ile aynı. İsabet raporu sürüme göre ayrılır.
 * - "v2": seçim kuralları ve rapor ölçümleri; önceki kayıtlar sürümsüzdür ("legacy"). Backend sürümüyle ilgisi yoktur.
 * - "+cal": seçilen tahminlerin olasılığı geçmiş isabete göre düzeltildi (ForecastCalibration).
 * - "+base": gol beklentisi puan durumundan hesaplanan değere bağlandı (GoalBaseline).
 */
public final class ForecastVersions {

    public static final String BASE = "v2";

    private ForecastVersions() {
    }

    /**
     * @param calibrated Kalibrasyon uygulandı mı
     * @param baseline Veriye dayalı gol beklentisi kullanıldı mı
     * @return Sürüm, ör. "v2+cal+base"
     */
    public static String of(boolean calibrated, boolean baseline) {
        return BASE + (calibrated ? "+cal" : "") + (baseline ? "+base" : "");
    }
}
