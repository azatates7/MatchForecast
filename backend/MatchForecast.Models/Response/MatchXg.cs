namespace MatchForecast.Models.Response;

/// <summary>
/// Bitmiş bir maçın iki takımının xG değeri (API-Football "expected_goals") ve korneri; sağlayıcı o maç için vermediyse değerler null.
/// Biten maçın xG'si değişmediği için önbelleğe uzun süre yazılır (CacheKeys.MatchXg).
/// </summary>
/// <param name="HomeTeamId">Ev sahibi takım numarası.</param>
/// <param name="HomeXg">Ev sahibinin xG'si.</param>
/// <param name="AwayTeamId">Deplasman takımı numarası.</param>
/// <param name="AwayXg">Deplasmanın xG'si.</param>
/// <param name="HomeCorners">Ev sahibinin kullandığı korner.</param>
/// <param name="AwayCorners">Deplasmanın kullandığı korner.</param>
public sealed record MatchXg(int HomeTeamId, double? HomeXg, int AwayTeamId, double? AwayXg, int? HomeCorners = null, int? AwayCorners = null);