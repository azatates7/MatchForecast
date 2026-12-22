using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/// <summary>
/// Ana sayfa "Günün öne çıkan maçları" kartı: hazır tahminin maç sonucu olasılıkları (%). Önbellekten / kayıttan okunur;
/// AI çağrılmaz. Maç bilgisi (takımlar, saat, skor, dakika, lig) frontend'deki maç listesinden alınır.
/// <paramref name="Broadcast"/>: Türkiye'deki yayıncı kanal (tahmin araştırmasından; bulunamadıysa null).
/// <paramref name="Importance"/>: maç büyüklüğü puanı (FeaturedImportance; büyük olan önce gösterilir).
/// <paramref name="Popular"/>: maçta PopularTeams'ten bir takım var; kartlarda büyüklükten önce gelir (6 kartın içinde olur).
/// <paramref name="WithLineups"/>: tahmin resmi 11'lerle üretildi (karttaki geri sayımda "Resmi 11 ile güncellendi").
/// <paramref name="TopPick"/>: tahmin listesinin ilki (maç sayfasındaki "Öne çıkan tahmin"); maç listesinde ve ana sayfadaki "Günün en güçlü tahmini"nde gösterilir.
/// <paramref name="LikelyScore"/>: en olası maç sonu skoru ("2-1"); eski kayıtta null.
/// </summary>
public sealed record FeaturedOutcome(int FixtureId, int Home, int Draw, int Away, string? Broadcast = null, int Importance = 0, bool Popular = false, bool WithLineups = false,
    FeaturedPick? TopPick = null, string? LikelyScore = null);

/// <summary>
/// Maçın en olası tahmini: adı ve olasılığı (%).
/// </summary>
public sealed record FeaturedPick(LocalizedText Label, int Confidence);

/// <summary>
/// Ana sayfa isabet şeridi: son <paramref name="Days"/> günde sonuçlanan seçilmiş tahminlerin isabeti (%).
/// Örnek azsa (<c>PickHitRate</c> null) şerit gösterilmez. <paramref name="Recent"/>: son değerlendirilen maçlar (en yeni önce, en fazla 5; ayrıntılı rapordaki tabloyla aynı satırlar).
/// <paramref name="Daily"/>: son 14 günün günlük isabeti (eskiden yeniye, her gün bir satır); o gün az tahmin sonuçlandıysa
/// HitRate null (çizgide boşluk). <paramref name="Calibration"/>: en çok örneği olan %60 ve üzeri güven aralığı ("%70–79 dediklerimizin %72'si tuttu"); yeterli örnek yoksa null. Oran null iken ikisi de boştur.
/// <paramref name="ResultMatches"/> / <paramref name="ResultAccuracy"/>: değerlendirilen maç sayısı ve maç sonucu (1X2) tahmininin isabeti (%; her maçın en olası sonucu).
/// Maç sayısı MinResultMatches'ten azsa oran null.
/// <paramref name="Buckets"/>: güven aralıklarına göre isabet (ana sayfadaki "Ortalamalar" tablosu; yönetimdeki kalibrasyonla aynı).
/// <paramref name="MarketStats"/>: tahmin türüne göre isabet, en çok tahmin yapılan önce (ana sayfadaki "Tahmin türüne göre" tablosu).
/// <paramref name="RecentNext"/>: Recent'in sonraki sayfasının imleci (GET /api/accuracy/summary/recent?before=...); başka maç yoksa null.
/// </summary>
public sealed record AccuracySummaryResponse(int Days, int Picks, double? PickHitRate, IReadOnlyList<AccuracySummaryMarket> Markets,
    IReadOnlyList<AccuracyMatchResponse> Recent, IReadOnlyList<AccuracyDayResponse>? Daily = null, AccuracyBucketResponse? Calibration = null,
    int ResultMatches = 0, double? ResultAccuracy = null, IReadOnlyList<AccuracyBucketResponse>? Buckets = null,
    IReadOnlyList<AccuracyMarketResponse>? MarketStats = null, string? RecentNext = null);

/// <summary>
/// "Son değerlendirilen maçlar" listesinin bir sayfası (en yeni önce).
/// </summary>
/// <param name="Items">Sayfadaki maçlar.</param>
/// <param name="NextCursor">Sonraki sayfanın imleci; son sayfadaysa null.</param>
public sealed record AccuracyRecentPage(IReadOnlyList<AccuracyMatchResponse> Items, string? NextCursor);

public sealed record AccuracySummaryMarket(string Market, LocalizedText Label, int Picks, double? HitRate);

/// <summary>
/// Giriş ekranının sol bölümü (GET /api/accuracy/summary/showcase, token istemez).
/// PickHitRate: son Days günün seçilmiş tahmin isabeti (%); örnek azsa null ve kart gösterilmez.
/// LastMatch: son değerlendirilen maç ve tahmininin sonucu; yoksa null.
/// </summary>
public sealed record LoginShowcaseResponse(int Days, int Picks, double? PickHitRate, LoginShowcaseMatch? LastMatch);

/// <summary>
/// Giriş ekranında gösterilen son değerlendirilen maç; Settlement maç sayfasındaki "Tahmin nasıl sonuçlandı ?" ile aynıdır.
/// </summary>
public sealed record LoginShowcaseMatch(int FixtureId, DateTime Kickoff, string League, string HomeTeam, string AwayTeam, MatchSettlementResponse Settlement);