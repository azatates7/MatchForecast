namespace MatchForecast.Models.Response;

/// <summary>
/// Gece analizine her zaman alınan takım (popular_teams). CreatedBy: ekleyen; ilk listede null.
/// </summary>
public sealed record PopularTeamResponse(int TeamId, string Name, DateTimeOffset CreatedAt, string? CreatedBy);