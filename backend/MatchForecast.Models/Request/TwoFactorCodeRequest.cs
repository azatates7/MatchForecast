namespace MatchForecast.Models.Request;

/// <summary>
/// POST /api/auth/2fa: giriş ikinci adımı. Code: authenticator'daki 6 haneli kod veya bir kurtarma kodu.
/// </summary>
public sealed record TwoFactorLoginRequest(string TwoFactorToken, string Code);

/// <summary>
/// Kod gerektiren 2FA işlemleri (etkinleştirme, kapatma, kurtarma kodlarını yenileme).
/// </summary>
public sealed record TwoFactorCodeRequest(string Code);