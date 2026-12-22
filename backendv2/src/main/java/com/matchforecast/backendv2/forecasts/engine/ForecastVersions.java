package com.matchforecast.backendv2.forecasts.engine;

/**
 * Tahmin sürümü (tahmin JSON'unda "version"); v1'deki ForecastVersions ile aynı. İsabet raporu sürüme göre ayrılır.
 * - "v2": seçim kuralları ve rapor ölçümleri; önceki kayıtlar sürümsüzdür ("legacy"). Backend sürümüyle ilgisi yoktur.
 * - "v3": gol beklentisi maç maç sezon verisinden (son maç ağırlığı, xG, Elo, eksik oyuncu payı), korner / kart ortalaması, maç sonunda küçük piyasa ağırlığı.
 * - "+cal": seçilen tahminlerin olasılığı geçmiş isabete göre düzeltildi (ForecastCalibration).
 * - "+base": gol beklentisi veriden hesaplanan değere bağlandı (GoalBaseline).
 */
public final class ForecastVersions {

    public static final String BASE = "v3";

    private ForecastVersions() {
    }

    /**
     * @param calibrated Kalibrasyon uygulandı mı
     * @param baseline Veriye dayalı gol beklentisi kullanıldı mı
     * @return Sürüm, ör. "v3+cal+base"
     */
    public static String of(boolean calibrated, boolean baseline) {
        return BASE + (calibrated ? "+cal" : "") + (baseline ? "+base" : "");
    }
}
