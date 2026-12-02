namespace MatchForecast.Models.Response;

/*
 * Maç istatistikleri (API-Football /fixtures/statistics), takım başına. Devre arasında alındığında ilk yarının istatistikleridir. Sağlayıcının vermediği alan null.
 */
/// <param name="Possession">Topa sahip olma yüzdesi (0-100).</param>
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