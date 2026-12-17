namespace MatchForecast.Models.Response;

/// <summary>
/// GET /api/me/phone: kayıtlı numaranın maskeli hali ve bekleyen değişiklik (kod gönderildi, henüz doğrulanmadı).
/// Numaranın kendisi hiçbir yanıtta yoktur; sunucuda yalnızca hash'i tutulur.
/// </summary>
public sealed record PhoneStatusResponse(string? Hint, bool Verified, string? PendingHint, DateTimeOffset? PendingExpiresAt);

/// <summary>
/// SMS kodu gönderildi (202): kodun gittiği numaranın maskeli hali ve ExpiresAt'e kadar girilmesi gereken kodun uzunluğu.
/// </summary>
public sealed record PhoneCodeSentResponse(string Hint, DateTimeOffset ExpiresAt, int CodeLength);

/// <summary>
/// POST /api/auth/phone-recovery/verify: kod doğru; şifre sıfırlama ekranı bu token'la açılır (POST /api/auth/reset-password).
/// </summary>
public sealed record PhoneRecoveryResponse(string ResetToken);