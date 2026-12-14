using System.ComponentModel.DataAnnotations;

namespace MatchForecast.Models.Request;

/// <summary>
/// POST /api/admin/jobs/popular-teams: gece analizine her zaman alınacak takım (API-Football numarası ve adı).
/// </summary>
public sealed record PopularTeamRequest(
    [Range(1, int.MaxValue)] int TeamId,
    [Required, MaxLength(100)] string Name);