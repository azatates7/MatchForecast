namespace MatchForecast.Api.Services.Forecast;

/*
 * Tahmin sürümü (ForecastResult.Version): isabet raporu sürüme göre ayrılır (AccuracyReportResponse.Versions), bir değişikliğin etkisi eski kayıtlarla karşılaştırılır.
 * - "v2": seçim kuralları ve rapor ölçümleri (Aralık 2026); önceki kayıtlar sürümsüzdür ("legacy").
 * - "+cal": seçilen tahminlerin olasılığı geçmiş isabete göre düzeltildi (ForecastCalibration; tabloda düzeltme varsa).
 * - "+base": gol beklentisi puan durumundan hesaplanan değere bağlandı (GoalBaseline; puan durumu varsa).
 * Prompt ya da model mantığı belirgin değişirse taban sürüm (Base) artırılır.
 */
public static class ForecastVersions
{
    public const string Base = "v2";

    /// <summary>
    /// Tahminin sürümü.
    /// </summary>
    /// <param name="calibrated">Kalibrasyon uygulandı mı</param>
    /// <param name="baseline">Veriye dayalı gol beklentisi kullanıldı mı</param>
    /// <returns>Sürüm, ör. "v2+cal+base"</returns>
    public static string Of(bool calibrated, bool baseline) => Base + (calibrated ? "+cal" : "") + (baseline ? "+base" : "");
}