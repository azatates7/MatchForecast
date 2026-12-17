using System.ComponentModel.DataAnnotations;

namespace MatchForecast.Models.Request;

/// <summary>
/// POST /api/me/phone: yöneticinin eklemek / değiştirmek istediği cep numarası (5XX XXX XX XX, başında 0 / +90 olabilir).
/// </summary>
public sealed record PhoneRequest([Required, MaxLength(32)] string Phone);

/// <summary>
/// SMS ile gelen 6 haneli kod.
/// </summary>
public sealed record PhoneCodeRequest([Required, MaxLength(16)] string Code);

/// <summary>
/// POST /api/auth/phone-recovery: SMS ile şifre kurtarmanın 1. adımı; e-posta ve hesaptaki doğrulanmış numara birlikte girilir.
/// </summary>
public sealed record PhoneRecoveryRequest([Required, EmailAddress, MaxLength(256)] string Email, [Required, MaxLength(32)] string Phone);

/// <summary>
/// POST /api/auth/phone-recovery/verify: SMS ile şifre kurtarmanın 2. adımı.
/// </summary>
public sealed record PhoneRecoveryVerifyRequest([Required, EmailAddress, MaxLength(256)] string Email, [Required, MaxLength(16)] string Code);