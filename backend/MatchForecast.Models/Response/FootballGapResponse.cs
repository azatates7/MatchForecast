namespace MatchForecast.Models.Response;

/// <summary>
/// Bzzoiro'da olmayıp API-Football'dan eklenen seçili takım maçlarının durumu (yönetim paneli => Veri kaynağı).
/// </summary>
/// <param name="Active">Maçlar Bzzoiro'dan okunuyor; değilse kontrol çalışmaz.</param>
/// <param name="Days">Takip edilen günler.</param>
public sealed record FootballGapResponse(bool Active, IReadOnlyList<FootballGapDayResponse> Days);

/// <summary>
/// Bir günün durumu.
/// </summary>
/// <param name="Date">Gün.</param>
/// <param name="CheckedAt">API-Football'a son başarılı sorulan an; hiç sorulmadıysa null.</param>
/// <param name="Failed">Bu kontrolde API-Football'dan cevap alınamadı.</param>
/// <param name="Matches">Eklenen maçlar.</param>
public sealed record FootballGapDayResponse(DateOnly Date, DateTimeOffset? CheckedAt, bool Failed, IReadOnlyList<FootballGapMatchResponse> Matches);

public sealed record FootballGapMatchResponse(int Id, string HomeTeam, string AwayTeam, string League, DateTimeOffset Kickoff, bool HasOdds, bool HasLineups);
