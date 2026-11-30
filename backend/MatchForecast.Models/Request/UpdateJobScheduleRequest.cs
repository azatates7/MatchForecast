namespace MatchForecast.Models.Request;

/// <summary>PUT /api/admin/jobs/daily-forecasts/schedule: gece maç analizinin her gün çalışacağı saat (İstanbul), "HH:mm".</summary>
public sealed record UpdateJobScheduleRequest(string Time);