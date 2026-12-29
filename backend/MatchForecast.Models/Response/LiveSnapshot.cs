using MatchForecast.Models.Common;

namespace MatchForecast.Models.Response;

/// <summary>
/// Bir maçın aynı anda okunan durumu ve olayları (bildirim taraması).
/// </summary>
/// <param name="Match">Durum, dakika ve skor.</param>
/// <param name="Events">Gol, kart ve diğer olaylar (zaman sırasıyla); kaynakta yoksa boş.</param>
public sealed record LiveSnapshot(MatchSummary Match, IReadOnlyList<MatchEvent> Events);
