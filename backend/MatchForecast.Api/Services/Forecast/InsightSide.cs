using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/// <summary>
/// Ek bilgilerin (MatchInsights) hesabında bir takımın verileri.
/// </summary>
/// <param name="Team">Takımın adı.</param>
/// <param name="TeamId">API-Football takım numarası; yoksa null.</param>
/// <param name="Goals">Tahminin gol beklentisi.</param>
/// <param name="Players">Oyuncularının sezon istatistiği.</param>
/// <param name="Lineup">Resmi 11'i; açıklanmadıysa null.</param>
/// <param name="Recent">Oynanmış son maçları.</param>
/// <param name="Next">Sonraki maçları.</param>
/// <param name="RestedRegulars">Resmi 11'de dinlendirilen düzenli oyuncu sayısı; bilinmiyorsa null.</param>
/// <param name="ProbableRested">Resmi 11 açıklanmadıysa muhtemel 11'de olmayan düzenli oyuncu sayısı; bilinmiyorsa null.</param>
public sealed record InsightSide(string Team, int? TeamId, double Goals, IReadOnlyList<PlayerSeasonStats> Players, TeamLineup? Lineup,
    IReadOnlyList<TeamRecentMatch> Recent, IReadOnlyList<TeamNextMatch> Next, int? RestedRegulars, int? ProbableRested = null)
{
    /// <summary>
    /// Oyuncunun eksik listesindeki durumu.
    /// </summary>
    /// <param name="player">Oyuncu.</param>
    /// <param name="absences">Eksik oyuncular (iki takım).</param>
    /// <returns>TeamAbsence durumu; listede değilse null.</returns>
    public string? StatusOf(PlayerSeasonStats player, IReadOnlyList<TeamAbsence> absences) =>
        absences.FirstOrDefault(a => a.Team == Team
            && (a.PlayerId == player.PlayerId || (a.PlayerId is null && string.Equals(a.Player, player.Name, StringComparison.OrdinalIgnoreCase))))?.Status;
}
