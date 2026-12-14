namespace MatchForecast.Models.Response;

/// <summary>
/// POST /api/auth/register (202): kod e-postaya gönderildi; ExpiresAt'e kadar /register/verify ile girilmeli.
/// </summary>
public sealed record RegistrationPendingResponse(string Email, DateTimeOffset ExpiresAt, int CodeLength);