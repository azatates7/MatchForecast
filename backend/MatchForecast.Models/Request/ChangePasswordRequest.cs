using System.ComponentModel.DataAnnotations;

namespace MatchForecast.Models.Request;

/// <summary>
/// "Hesabım" › Şifreyi değiştir: mevcut şifre (şifresi olmayan Google hesabında boş) ve yeni şifre.
/// </summary>
/// <remarks>
/// "currentPassword" ve "newPassword" alanları log'da maskelenir (LoggingMiddleware).
/// </remarks>
public sealed record ChangePasswordRequest(
    [MaxLength(128)] string? CurrentPassword,
    [Required, MinLength(8), MaxLength(128)] string NewPassword);