using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/// <summary>
/// Bir maçın tahmin sonucu: olasılıklar, beklentiler, en olası tahminler ve maç bilgileri.
/// </summary>
/// <param name="Match">Maç özeti (takımlar, başlama, durum, skor).</param>
/// <param name="Summary">Maçın kısa özeti, Türkçe ve İngilizce.</param>
/// <param name="Outcomes">Maç sonucu, ilk yarı, karşılıklı gol ve penaltı olasılıkları, olası skorlar.</param>
/// <param name="Stats">Gol, korner ve kart beklentileri.</param>
/// <param name="Predictions">En olası tahminler, güvene göre sıralı.</param>
/// <param name="GeneratedAt">Tahminin üretildiği an.</param>
/// <param name="Absences">
/// Tahmin üretilirken prompt'a giren eksik oyuncu raporu (maç günü resmi açıklamalardan).
/// Ekranda da gösterilir; modelin hangi bilgiyle çalıştığını kullanıcı da görür.
/// null: eski kayıt (rapor yok).
/// </param>
/// <param name="Market">
/// Model ile bahis piyasasının karşılaştırması.
/// Misafire dönmez (forecast.market yetkisi verilmediyse null); oran bulunamadıysa veya eski kayıtsa null.
/// </param>
/// <param name="Coaches">Teknik direktörler (API-Football); alınamadıysa veya eski kayıtsa null.</param>
/// <param name="Lineups">
/// Resmi ilk 11'ler (API-Football).
/// Maça yakın (ForecastOptions.PreMatchMinutes içinde) açıklandıysa doludur; tahmin üretilirken varsa prompt'a girer, okunurken de eklenir.
/// Muhtemel 11'ler Absences.Lineups'tadır.
/// </param>
/// <param name="PreMatchRefreshAt">
/// Maç öncesi otomatik yeniden analizin planlandığı zaman (başlama − PreMatchMinutes).
/// Yalnızca okunurken, bu zaman henüz gelmediyse ve özellik açıksa doldurulur; önbelleğe yazılmaz.
/// </param>
/// <param name="Weather">
/// Başlama saatindeki hava (stat şehri, Open-Meteo); tahmin üretilirken prompt'a girer.
/// Alınamadıysa null.
/// </param>
/// <param name="SecondHalf">İkinci yarı analizi: devre arasında bir kez üretilir, sonra değişmez; yoksa null.</param>
/// <param name="Previous">
/// Maç öncesi yenilemeden (resmi 11'le) önceki tahminin özeti; ekranda "tahmin değişti / değişmedi" notu için.
/// Yalnızca maç öncesi otomatik yenilemede önceki tahmin varsa dolu; diğer durumlarda null.
/// </param>
/// <param name="Version">
/// Tahmin sürümü (ForecastVersions): isabet raporunda değişikliklerin etkisini eski kayıtlarla karşılaştırmak için.
/// Ör. "v2+cal+base": kalibrasyon ve veriye dayalı gol beklentisi uygulandı; eski kayıtlarda null.
/// </param>
/// <param name="LineupsAfterForecast">
/// true: resmi 11 tahminden sonra açıklandı, okunurken eklendi; tahmin henüz bu 11'le yenilenmedi.
/// Yalnızca okunurken doldurulur; önbelleğe yazılmaz.
/// </param>
/// <param name="Insights">Gol atma ihtimalleri, yapay zekaların skorları, maçın önemi gibi ek bilgiler; eski kayıtlarda null.</param>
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
    SecondHalfForecast? SecondHalf = null,
    PreviousForecast? Previous = null,
    string? Version = null,
    bool LineupsAfterForecast = false,
    MatchInsights? Insights = null);