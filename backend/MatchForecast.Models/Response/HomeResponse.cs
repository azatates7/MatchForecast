using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/// <summary>
/// Ana sayfa "Günün öne çıkan maçları" kartı: hazır tahminin maç sonucu olasılıkları (%). Önbellekten / kayıttan okunur;
/// AI çağrılmaz. Maç bilgisi (takımlar, saat, skor, dakika, lig) frontend'deki maç listesinden alınır.
/// <paramref name="Broadcast"/>: Türkiye'deki yayıncı kanal (tahmin araştırmasından; bulunamadıysa null).
/// </summary>
public sealed record FeaturedOutcome(int FixtureId, int Home, int Draw, int Away, string? Broadcast = null);

/// <summary>
/// Ana sayfa isabet şeridi: son <paramref name="Days"/> günde sonuçlanan seçilmiş tahminlerin isabeti (%).
/// Örnek azsa (<c>PickHitRate</c> null) şerit gösterilmez.
/// </summary>
public sealed record AccuracySummaryResponse(int Days, int Picks, double? PickHitRate, IReadOnlyList<AccuracySummaryMarket> Markets);

public sealed record AccuracySummaryMarket(string Market, LocalizedText Label, int Picks, double? HitRate);