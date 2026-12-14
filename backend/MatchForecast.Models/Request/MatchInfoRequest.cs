using System.ComponentModel.DataAnnotations;

namespace MatchForecast.Models.Request;

/// <summary>
/// PUT /api/admin/match-info/{fixtureId}: maç bilgisi düzeltmeleri; boş alan düzeltmeyi kaldırır.
/// </summary>
public sealed record MatchInfoRequest(
    [MaxLength(100)] string? Broadcast);