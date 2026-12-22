namespace MatchForecast.Models.Response;

/// <summary>
/// Bitmiş lig maçının takım istatistikleri (API-Football fixtures?ids=): sezon ortalamaları (SeasonRatings) için.
/// </summary>
/// <param name="FixtureId">API-Football maç numarası.</param>
/// <param name="HomeXg">Ev sahibinin xG'si; sağlayıcı vermediyse null.</param>
/// <param name="AwayXg">Deplasman takımının xG'si; sağlayıcı vermediyse null.</param>
/// <param name="Corners">İki takımın toplam korneri; istatistik yoksa null.</param>
/// <param name="YellowCards">İki takımın toplam sarı kartı; istatistik yoksa null.</param>
public sealed record FixtureStats(int FixtureId, double? HomeXg = null, double? AwayXg = null, int? Corners = null, int? YellowCards = null);
