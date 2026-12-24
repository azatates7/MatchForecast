namespace MatchForecast.Models.Response;

/// <summary>
/// Bet365'in maç öncesi oranları, olduğu gibi (marj çıkarılmaz). Yalnızca Admin görür; tahmin yanıtına ve "Bana Sor" verisine girmez.
/// </summary>
/// <param name="Home">Ev sahibi kazanır; oran yoksa null (diğerlerinde de).</param>
/// <param name="Draw">Beraberlik.</param>
/// <param name="Away">Deplasman kazanır.</param>
/// <param name="Over25">2,5 gol üstü.</param>
/// <param name="Under25">2,5 gol altı.</param>
/// <param name="BttsYes">Karşılıklı gol var.</param>
/// <param name="BttsNo">Karşılıklı gol yok.</param>
/// <param name="FirstHalfHome">İlk yarı ev sahibi.</param>
/// <param name="FirstHalfDraw">İlk yarı beraberlik.</param>
/// <param name="FirstHalfAway">İlk yarı deplasman.</param>
/// <param name="UpdatedAt">Oranların API-Football'daki güncellenme zamanı (ISO 8601); bilinmiyorsa null.</param>
public sealed record Bet365Odds(double? Home, double? Draw, double? Away, double? Over25, double? Under25, double? BttsYes, double? BttsNo,
    double? FirstHalfHome, double? FirstHalfDraw, double? FirstHalfAway, string? UpdatedAt);
