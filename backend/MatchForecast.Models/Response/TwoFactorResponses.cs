namespace MatchForecast.Models.Response;

/// <summary>
/// Şifre (veya Google) doğru ama hesapta iki adımlı doğrulama açık: token yerine bu döner. Kod POST /api/auth/2fa ile TwoFactorToken'la birlikte gönderilir. TwoFactorToken kısa ömürlüdür (Auth:TwoFactorChallengeMinutes).
/// ExpiresInSeconds aynı süredir: ekran geri sayımı bununla kurar, cihazın saati yanlış olsa da süre doğru işler.
/// </summary>
public sealed record TwoFactorChallengeResponse(bool TwoFactorRequired, string TwoFactorToken, DateTimeOffset ExpiresAt,
    int ExpiresInSeconds);

/// <summary>
/// GET /api/me/2fa: açık mı ve kalan kurtarma kodu sayısı.
/// </summary>
public sealed record TwoFactorStatusResponse(bool Enabled, int RecoveryCodesLeft);

/// <summary>
/// POST /api/me/2fa/setup: authenticator uygulamasına eklenecek bilgiler. QrCodePng bir data URI'dir (img src'ye verilir);
/// Secret QR okutulamazsa elle girmek için (Base32, 4'lü gruplar).
/// </summary>
public sealed record TwoFactorSetupResponse(string Secret, string OtpAuthUri, string QrCodePng);

/// <summary>
/// Kurtarma kodları: yalnızca bir kez gösterilir, sunucuda yalnızca hash'leri tutulur.
/// </summary>
public sealed record TwoFactorRecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);