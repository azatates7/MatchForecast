namespace MatchForecast.Models.Request;

/// <summary>
/// PUT /api/admin/jobs/daily-forecasts/schedule: gece maç analizinin her gün çalışacağı saatler (İstanbul), "SS:dd".
/// </summary>
public sealed record UpdateJobScheduleRequest(IReadOnlyList<string> Times);