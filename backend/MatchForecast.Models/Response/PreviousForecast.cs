namespace MatchForecast.Models.Response;

/// <summary>
/// Maç öncesi yenilemeden (resmi 11'le) önceki tahminin özeti; ekranda ve bildirimde "tahmin değişti mi" için.
/// </summary>
/// <remarks>
/// Yalnızca maç öncesi otomatik yenilemede (ForecastInitiators.PreMatch) önceki tahmin varsa doldurulur ve tahminle birlikte kaydedilir.
/// </remarks>
/// <param name="GeneratedAt">Önceki tahminin üretildiği an.</param>
/// <param name="Outcomes">Önceki tahminin olasılıkları ve olası skorları.</param>
public sealed record PreviousForecast(DateTimeOffset GeneratedAt, OutcomeProbabilities Outcomes);