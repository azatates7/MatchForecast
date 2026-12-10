namespace MatchForecast.Models.Response;

/// <summary>
/// Bir takımın maç istatistikleri (API-Football /fixtures/statistics).
/// </summary>
/// <remarks>
/// Devre arasında alındığında ilk yarının istatistikleridir.
/// Sağlayıcının vermediği alan null.
/// </remarks>
/// <param name="Shots">Toplam şut.</param>
/// <param name="ShotsOnTarget">İsabetli şut.</param>
/// <param name="Possession">Topa sahip olma yüzdesi (0-100).</param>
/// <param name="Corners">Korner.</param>
/// <param name="YellowCards">Sarı kart.</param>
/// <param name="RedCards">Kırmızı kart.</param>
/// <param name="Fouls">Faul.</param>
/// <param name="ExpectedGoals">xG (API "expected_goals"); her ligde yok.</param>
public sealed record TeamMatchStats(
    int? Shots,
    int? ShotsOnTarget,
    int? Possession,
    int? Corners,
    int? YellowCards,
    int? RedCards,
    int? Fouls,
    double? ExpectedGoals);

public sealed record MatchStatistics(TeamMatchStats Home, TeamMatchStats Away);