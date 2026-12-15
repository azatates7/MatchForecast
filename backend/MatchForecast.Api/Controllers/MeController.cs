using System.Globalization;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Common;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;

namespace MatchForecast.Api.Controllers;

// Giriş yapmış kullanıcının kendi bilgileri ve hesabını silmesi ("Hesabım"). Fallback policy sayesinde token ister; her rol (misafir dahil) okuyabilir, misafir silemez.
[ApiController]
[Route("api/me")]
public sealed class MeController(AppDbContext db, AuthService auth) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<MeResponse>> Get(CancellationToken cancellationToken)
    {
        var userName = User.FindFirst(JwtTokenService.NameClaimType)?.Value ?? string.Empty;
        var roles = User.FindAll(JwtTokenService.RoleClaimType).Select(x => x.Value).ToList();
        var permissions = User.FindAll(JwtTokenService.PermissionClaimType).Select(x => x.Value).ToList();

        // Görünen ad ve e-posta token'da yok; veritabanından okunur. Kullanıcı bulunamazsa kullanıcı adıyla devam edilir.
        // Misafirin e-postası gösterilmez (ortak hesap).
        string? displayName = null, email = null;
        DateTime? createdAt = null;
        var twoFactorRequired = false;
        var hasPassword = false;
        if (int.TryParse(User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            var row = await db.Users.AsNoTracking().Where(x => x.Id == id)
                .Select(x => new { x.DisplayName, x.Email, x.TwoFactorEnabled, x.CreatedAt, HasPassword = x.PasswordHash != null }).FirstOrDefaultAsync(cancellationToken);
            displayName = row?.DisplayName;
            // "Hesabım" bilgileri yalnızca üyeye; misafir ortak hesaptır. Yeniden açılmış hesapta açılış tarihi yeniden kayıt anıdır (ilk kayıt anı FirstCreatedAt kullanıcıya gösterilmez: hesap yepyeni görünür).
            if (row is not null && !roles.Contains(RoleNames.Guest))
            {
                createdAt = row.CreatedAt;
                hasPassword = row.HasPassword;
            }

            email = roles.Contains(RoleNames.Guest) || string.IsNullOrWhiteSpace(row?.Email) ? null : row.Email;
            // Admin rolü token'dan çıkarıldığı için (AuthService) veritabanından bakılır: doğrudan veya grup üzerinden Admin.
            twoFactorRequired = row is { TwoFactorEnabled: false }
                && await db.Users.Where(x => x.Id == id).AnyAsync(AdminGuard.IsAdmin, cancellationToken);
        }

        var guestLeague = roles.Contains(RoleNames.Guest) ? GuestAccess.LeagueKey(GuestAccess.IsAbroad(HttpContext)) : null;

        return new MeResponse(userName, displayName, roles, permissions, email, twoFactorRequired, guestLeague, createdAt, hasPassword);
    }

    /// <summary>
    /// Kendi şifresini değiştirir (AuthService.ChangePasswordAsync): diğer oturumlar kapanır, bu oturum için yeni token döner.
    /// </summary>
    /// <remarks>
    /// Şifresi olan hesapta mevcut şifre gerekir; yalnızca Google ile giren hesap mevcut şifre olmadan şifre belirler.
    /// Hatalı mevcut şifre giriş kilidi sayacına eklenir ve IP başına giriş isteği sınırı uygulanır.
    /// </remarks>
    /// <param name="request">Mevcut ve yeni şifre</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Yeni token çifti ya da 400 ve hata metni</returns>
    [HttpPost("password")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<TokenResponse>> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (!int.TryParse(User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T("Hesap bulunamadı.", "Account not found."));

        var (token, error) = await auth.ChangePasswordAsync(id, request.CurrentPassword, request.NewPassword, cancellationToken);
        if (token is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: error);

        return token;
    }

    /// <summary>
    /// Kendi hesabını siler (yumuşak silme, AuthService.DeleteAccountAsync); tüm oturumlar kapanır.
    /// </summary>
    /// <remarks>
    /// Aynı e-postayla yeniden kayıt hesabı geri açar. Misafir ve son aktif Admin silinemez (400).
    /// </remarks>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>204 ya da 400 ve hata metni</returns>
    [HttpDelete]
    public async Task<IActionResult> Delete(CancellationToken cancellationToken)
    {
        if (!int.TryParse(User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T("Hesap bulunamadı.", "Account not found."));

        if (await auth.DeleteAccountAsync(id, cancellationToken) is { } error)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: error);

        return NoContent();
    }
}