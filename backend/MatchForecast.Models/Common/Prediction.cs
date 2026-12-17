namespace MatchForecast.Models.Common;

// Confidence: hesaplanan gerçekleşme olasılığı (0-100); modelin verdiği bir puan değildir. Kalibrasyon açıksa geçmiş isabete göre düzeltilmiş değerdir (ForecastCalibration).
// RawConfidence: kalibrasyondan önceki olasılık; kalibrasyon bununla öğrenir (düzeltilmiş değerden öğrenseydi kendi düzeltmesini tekrar düzeltirdi). Kalibrasyon uygulanmadıysa ya da eski kayıtta null.
public sealed record Prediction(
    int Rank,
    LocalizedText Label,
    string Market,
    string Selection,
    int Confidence,
    LocalizedText Reasoning,
    int? RawConfidence = null);