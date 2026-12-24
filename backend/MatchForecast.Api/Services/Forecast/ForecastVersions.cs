namespace MatchForecast.Api.Services.Forecast;

/*
 * Tahmin sürümü (ForecastResult.Version): isabet raporu sürüme göre ayrılır (AccuracyReportResponse.Versions), bir değişikliğin etkisi eski kayıtlarla karşılaştırılır.
 * - "v2": seçim kuralları ve rapor ölçümleri (Aralık 2026); önceki kayıtlar sürümsüzdür ("legacy").
 * - "v3": gol beklentisi maç maç sezon verisinden (son maç ağırlığı, xG, Elo, eksik oyuncu payı), korner / kart ortalaması, maç sonunda küçük piyasa ağırlığı (Aralık 2026).
 * - "v4": tarafsız saha, seyircisiz maç, aradaki maçlar, derbi kartları, resmi 11'in gücü, kaleci / savunma eksikleri alt liglerin güç farkı ve kupada aynı ligden takımların lig hesabı (Aralık 2026).
 * - "v5": sarı kart beklentisinde hakemin ortalaması, iki maçlı UEFA eşleşmesinin rövanşında ilk maçın skoru (Aralık 2026).
 * - "v6": şampiyonluğu garantileyen takımın rakibinin gol beklentisi, tahminin yanındaki ek bilgiler (Aralık 2026).
 * - "+cal": seçilen tahminlerin olasılığı geçmiş isabete göre düzeltildi (ForecastCalibration; tabloda düzeltme varsa).
 * - "+base": gol beklentisi veriden hesaplanan değere bağlandı (GoalBaseline; veri varsa).
 * Prompt ya da model mantığı belirgin değişirse taban sürüm (Base) artırılır.
 */
public static class ForecastVersions
{
    public const string Base = "v6";

    /// <summary>
    /// Tahminin sürümü.
    /// </summary>
    /// <param name="calibrated">Kalibrasyon uygulandı mı</param>
    /// <param name="baseline">Veriye dayalı gol beklentisi kullanıldı mı</param>
    /// <returns>Sürüm, ör. "v6+cal+base"</returns>
    public static string Of(bool calibrated, bool baseline) => Base + (calibrated ? "+cal" : "") + (baseline ? "+base" : "");
}