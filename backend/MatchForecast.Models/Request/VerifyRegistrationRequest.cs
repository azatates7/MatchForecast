using System.ComponentModel.DataAnnotations;

namespace MatchForecast.Models.Request;

/// <summary>
/// POST /api/auth/register/verify: kayıtta e-postaya gönderilen 6 haneli kod.
/// </summary>
public sealed record VerifyRegistrationRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MaxLength(20)] string Code);