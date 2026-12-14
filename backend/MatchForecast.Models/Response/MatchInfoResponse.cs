namespace MatchForecast.Models.Response;

/// <summary>
/// Admin paneli Maç bilgileri: bir maçın elle girilen düzeltmeleri ve maçı tanıtan bilgiler.
/// </summary>
/// <remarks>
/// DetectedBroadcast: araştırmanın (Gemini) bulduğu yayıncı; yalnızca tek maç sorgusunda dolar, listede null.
/// UpdatedAt / UpdatedBy: düzeltme yoksa null.
/// </remarks>
public sealed record MatchInfoResponse(
    int FixtureId,
    string MatchLabel,
    string? League,
    DateTimeOffset? Kickoff,
    string? Broadcast,
    string? DetectedBroadcast,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy);