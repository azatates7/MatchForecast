using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/*
 * GET /api/accuracy: seçilen dönemde (başlama saatine göre) tahmin edilen maçların sonuçlarla karşılaştırması.
 * Oranlar yüzde (0-100, 1 ondalık); örnek yoksa null. Tarihler İstanbul saatidir.
 * - Maç sonucu (1X2): en yüksek olasılıklı sonucun tutma oranı ve Brier skoru (0 = kusursuz, 2 = en kötü; üç sonuca da %33 veren tahminci 0,667 alır, bunun altı tahminin işe yaradığını gösterir).
 * - Seçilen tahminler: "En olası N tahmin" listesindeki her seçenek ayrı sayılır. Kalibrasyon: güven aralığına göre gerçekleşme oranı; iyi kalibre edilmiş bir modelde "%70" denen seçeneklerin ~%70'i tutar.
 * - Karar verilemeyen seçenekler (sarı kart istatistiği veya ilk yarı skoru olmayan maçlar) sayılmaz (UnsettledPicks).
 * - Sources: model / piyasa / harman olasılıklarının aynı maçlardaki Brier skorları (piyasa oranı kaydedilmiş maçlar); hangisinin daha iyi tahmin ettiğini gösterir.
 * - Versions: tahmin sürümüne (ForecastVersions) göre seçilmiş tahmin isabeti ve Brier; bir değişikliğin (kalibrasyon, veriye dayalı gol beklentisi) etkisini eski kayıtlarla karşılaştırmak için. Sürümü olmayan eski kayıtlar "legacy".
 */
public sealed record AccuracyReportResponse(
    DateOnly From,
    DateOnly To,
    AccuracyTotalsResponse Totals,
    IReadOnlyList<AccuracyBucketResponse> Calibration,
    IReadOnlyList<AccuracyMarketResponse> Markets,
    IReadOnlyList<AccuracyGroupResponse> ByAbsences,
    IReadOnlyList<AccuracyMatchResponse> Recent,
    IReadOnlyList<AccuracyDayResponse>? Daily = null,
    IReadOnlyList<AccuracySourceResponse>? Sources = null,
    IReadOnlyList<AccuracyVersionResponse>? Versions = null);

/// <summary>
/// Aynı maçlarda model, piyasa ve harman olasılıklarının Brier skoru (küçük olan daha iyi).
/// </summary>
/// <param name="Key">"result": maç sonucu 1X2 (üç sonucun toplamı, 0–2); "over25": 2,5 üst (0–1); "bttsYes": karşılıklı gol var (0–1).</param>
/// <param name="Label">Ekrandaki ad.</param>
/// <param name="Matches">Piyasa oranı kaydedilmiş, değerlendirilen maç sayısı.</param>
/// <param name="Model">Modelin Brier skoru.</param>
/// <param name="Market">Piyasanın (marjı çıkarılmış oranlar) Brier skoru.</param>
/// <param name="Blended">Harmanın (Forecast:MarketWeight) Brier skoru.</param>
public sealed record AccuracySourceResponse(string Key, LocalizedText Label, int Matches, double Model, double Market, double Blended);

/// <summary>
/// Tahmin sürümüne göre seçilmiş tahminlerin isabeti.
/// </summary>
/// <param name="Version">Tahmin sürümü (ForecastVersions); eski kayıtlar "legacy".</param>
/// <param name="Matches">Değerlendirilen maç sayısı.</param>
/// <param name="Picks">Değerlendirilen seçilmiş tahmin sayısı.</param>
/// <param name="Hits">Tutan seçilmiş tahmin sayısı.</param>
/// <param name="HitRate">İsabet oranı (%); tahmin yoksa null.</param>
/// <param name="AverageConfidence">Ortalama güven (%); tahmin yoksa null.</param>
/// <param name="Brier">Seçilmiş tahminlerin Brier skoru (0–1, küçük olan daha iyi); tahmin yoksa null.</param>
public sealed record AccuracyVersionResponse(string Version, int Matches, int Picks, int Hits, double? HitRate, double? AverageConfidence, double? Brier);

/// <summary>
/// Bir gün (başlama saatine göre, İstanbul) sonuçlanan seçilmiş tahminler; tarihe göre artan.
/// </summary>
public sealed record AccuracyDayResponse(DateOnly Date, int Picks, int Hits, double? HitRate);

/// <summary>
/// Seçilen dönemin isabet toplamları.
/// </summary>
/// <param name="Forecasts">Dönemde başlamış, tahmini olan maçlar.</param>
/// <param name="Evaluated">Sonucu alınmış ve değerlendirilen maçlar.</param>
/// <param name="Pending">Sonucu henüz alınmamış (devam ediyor veya toplanmadı).</param>
/// <param name="Void">Ertelenen / iptal edilen maçlar.</param>
/// <param name="Excluded">Değerlendirme dışı: tahmin maç başladıktan sonra üretilmiş (yenilenmiş) veya kayıt okunamadı.</param>
/// <param name="ResultHits">Maç sonucu (1X2) tahmini tutan maç sayısı.</param>
/// <param name="ResultAccuracy">Maç sonucu isabet oranı (%); değerlendirilen maç yoksa null.</param>
/// <param name="BrierScore">Maç sonucu olasılıklarının Brier skoru (0 = kusursuz, 2 = en kötü); değerlendirilen maç yoksa null.</param>
/// <param name="Picks">Değerlendirilen seçilmiş tahmin sayısı.</param>
/// <param name="PickHits">Tutan seçilmiş tahmin sayısı.</param>
/// <param name="PickHitRate">Seçilmiş tahminlerin isabet oranı (%); seçilmiş tahmin yoksa null.</param>
/// <param name="AverageConfidence">Seçilmiş tahminlerin ortalama güveni (%); seçilmiş tahmin yoksa null.</param>
/// <param name="UnsettledPicks">Karar verilemeyen seçenekler (sarı kart istatistiği veya ilk yarı skoru olmayan maçlar).</param>
public sealed record AccuracyTotalsResponse(
    int Forecasts,
    int Evaluated,
    int Pending,
    int Void,
    int Excluded,
    int ResultHits,
    double? ResultAccuracy,
    double? BrierScore,
    int Picks,
    int PickHits,
    double? PickHitRate,
    double? AverageConfidence,
    int UnsettledPicks);

/// <summary>
/// Güven aralığı [From, To] içindeki seçilen tahminler.
/// </summary>
public sealed record AccuracyBucketResponse(int From, int To, int Picks, int Hits, double? HitRate, double? AverageConfidence);

/// <summary>
/// Tahmin türüne göre seçilmiş tahminler.
/// </summary>
/// <param name="Market">Tahmin türü (ForecastCatalog market adı).</param>
/// <param name="Label">Ekrandaki ad.</param>
/// <param name="Picks">Değerlendirilen seçilmiş tahmin sayısı.</param>
/// <param name="Hits">Tutan seçilmiş tahmin sayısı.</param>
/// <param name="HitRate">İsabet oranı (%); tahmin yoksa null.</param>
/// <param name="AverageConfidence">Ortalama güven (%); tahmin yoksa null.</param>
/// <param name="Brier">Brier skoru (0–1, küçük olan daha iyi): güven ile sonucun (tuttu = 1) farkının karelerinin ortalaması; isabet oranından farklı olarak "%90 dedik tutmadı"yı "%55 dedik tutmadı"dan ağır cezalandırır.</param>
public sealed record AccuracyMarketResponse(string Market, LocalizedText Label, int Picks, int Hits, double? HitRate, double? AverageConfidence, double? Brier = null);

/// <summary>
/// Tahminin eksik oyuncu listesiyle üretilip üretilmediğine göre gruplanmış isabet.
/// </summary>
/// <param name="Key">"WithAbsences": tahmin eksik oyuncu listesiyle üretildi; "WithoutAbsences": liste yoktu / alınamadı.</param>
/// <param name="Matches">Gruptaki değerlendirilen maç sayısı.</param>
/// <param name="ResultHits">Maç sonucu (1X2) tahmini tutan maç sayısı.</param>
/// <param name="ResultAccuracy">Maç sonucu isabet oranı (%); maç yoksa null.</param>
/// <param name="Picks">Değerlendirilen seçilmiş tahmin sayısı.</param>
/// <param name="PickHits">Tutan seçilmiş tahmin sayısı.</param>
/// <param name="PickHitRate">Seçilmiş tahminlerin isabet oranı (%); seçilmiş tahmin yoksa null.</param>
public sealed record AccuracyGroupResponse(string Key, int Matches, int ResultHits, double? ResultAccuracy, int Picks, int PickHits, double? PickHitRate);

/// <summary>
/// Dönemdeki bir maçın tahmin ve sonuç karşılaştırması.
/// </summary>
/// <param name="FixtureId">API-Football maç numarası.</param>
/// <param name="Kickoff">Başlama saati (İstanbul).</param>
/// <param name="League">Lig adı.</param>
/// <param name="HomeTeam">Ev sahibi takım.</param>
/// <param name="AwayTeam">Deplasman takımı.</param>
/// <param name="Score">Maç sonu skoru ("2-1").</param>
/// <param name="HalfTimeScore">İlk yarı skoru ("1-0"); bilinmiyorsa null.</param>
/// <param name="PredictedResult">"Home" | "Draw" | "Away": en yüksek olasılıklı sonuç.</param>
/// <param name="PredictedProbability">En yüksek olasılıklı sonucun olasılığı (%).</param>
/// <param name="ResultHit">Maç sonucu tahmini tuttu mu.</param>
/// <param name="Picks">Değerlendirilen seçilmiş tahmin sayısı.</param>
/// <param name="PickHits">Tutan seçilmiş tahmin sayısı.</param>
/// <param name="HadAbsences">Tahmin eksik oyuncu listesiyle üretildi mi.</param>
/// <param name="TopPick">Öne çıkan (ilk sıradaki) tahmin ve sonucu; sonucu belirlenemiyorsa null.</param>
public sealed record AccuracyMatchResponse(
    int FixtureId,
    DateTime Kickoff,
    string League,
    string HomeTeam,
    string AwayTeam,
    string Score,
    string? HalfTimeScore,
    string PredictedResult,
    int PredictedProbability,
    bool ResultHit,
    int Picks,
    int PickHits,
    bool HadAbsences,
    AccuracyTopPick? TopPick = null);

/// <summary>
/// Maçın öne çıkan tahmini ve sonucu.
/// </summary>
/// <param name="Label">Tahminin adı ("2,5 gol üstü").</param>
/// <param name="Confidence">Güven (%).</param>
/// <param name="Hit">Tuttu mu.</param>
public sealed record AccuracyTopPick(LocalizedText Label, int Confidence, bool Hit);