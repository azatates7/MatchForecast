using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/// <param name="Absences">
/// Tahmin üretilirken prompt'a giren eksik oyuncu raporu (maç günü resmi açıklamalardan). Ekranda da gösterilir;
/// modelin hangi bilgiyle çalıştığını kullanıcı da görür. null: eski kayıt (rapor yok).
/// </param>
/// <param name="Market">
/// Model ile bahis piyasasının karşılaştırması. Yalnızca forecast.market yetkisi olanlara döner (diğerlerinde null);
/// oran bulunamadıysa veya eski kayıtsa null.
/// </param>
/// <param name="Coaches">Teknik direktörler (API-Football); alınamadıysa veya eski kayıtsa null.</param>
/// <param name="Lineups">
/// Resmi ilk 11'ler (API-Football). Maça yakın (ForecastOptions.PreMatchMinutes içinde) açıklandıysa doludur; tahmin
/// üretilirken varsa prompt'a girer, okunurken de eklenir. Muhtemel 11'ler Absences.Lineups'tadır.
/// </param>
/// <param name="PreMatchRefreshAt">
/// Maç öncesi otomatik yeniden analizin planlandığı zaman (başlama − PreMatchMinutes). Yalnızca okunurken, bu zaman
/// henüz gelmediyse ve özellik açıksa doldurulur; önbelleğe yazılmaz.
/// </param>
/// <param name="SecondHalf">İkinci yarı analizi: devre arasında bir kez üretilir, sonra değişmez; yoksa null.</param>
/// <param name="Weather">Başlama saatindeki hava (stat şehri, Open-Meteo); tahmin üretilirken prompt'a girer. Alınamadıysa null.</param>
public sealed record ForecastResult(
    MatchSummary Match,
    LocalizedText Summary,
    OutcomeProbabilities Outcomes,
    IReadOnlyList<StatProjection> Stats,
    IReadOnlyList<Prediction> Predictions,
    DateTimeOffset GeneratedAt,
    AbsenceReport? Absences = null,
    MarketComparison? Market = null,
    MatchCoaches? Coaches = null,
    IReadOnlyList<TeamLineup>? Lineups = null,
    DateTimeOffset? PreMatchRefreshAt = null,
    MatchWeather? Weather = null,
    SecondHalfForecast? SecondHalf = null);