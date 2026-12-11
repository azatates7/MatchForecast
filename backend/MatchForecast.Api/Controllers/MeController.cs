using System.Globalization;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;

namespace MatchForecast.Api.Controllers;

// Giriş yapmış kullanıcının kendi bilgileri. Fallback policy sayesinde token ister; her rol (misafir dahil) erişebilir.
[ApiController]
[Route("api/me")]
public sealed class MeController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<MeResponse>> Get(CancellationToken ct)
    {
        var userName = User.FindFirst(JwtTokenService.NameClaimType)?.Value ?? string.Empty;
        var roles = User.FindAll(JwtTokenService.RoleClaimType).Select(x => x.Value).ToList();
        var permissions = User.FindAll(JwtTokenService.PermissionClaimType).Select(x => x.Value).ToList();

        // Görünen ad ve e-posta token'da yok; veritabanından okunur. Kullanıcı bulunamazsa kullanıcı adıyla devam edilir.
        // Misafirin e-postası gösterilmez (ortak hesap).
        string? displayName = null, email = null;
        var twoFactorRequired = false;
        if (int.TryParse(User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            var row = await db.Users.AsNoTracking().Where(x => x.Id == id)
                .Select(x => new { x.DisplayName, x.Email, x.TwoFactorEnabled }).FirstOrDefaultAsync(ct);
            displayName = row?.DisplayName;
            email = roles.Contains(RoleNames.Guest) || string.IsNullOrWhiteSpace(row?.Email) ? null : row.Email;
            // Admin rolü token'dan çıkarıldığı için (AuthService) veritabanından bakılır: doğrudan veya grup üzerinden Admin.
            twoFactorRequired = row is { TwoFactorEnabled: false }
                && await db.Users.Where(x => x.Id == id).AnyAsync(AdminGuard.IsAdmin, ct);
        }

        var guestLeague = roles.Contains(RoleNames.Guest) ? GuestAccess.LeagueKey(GuestAccess.IsAbroad(HttpContext)) : null;

        return new MeResponse(userName, displayName, roles, permissions, email, twoFactorRequired, guestLeague);
    }
}