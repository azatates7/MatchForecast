using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Models.Common;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Controllers;

/*
 * Giriş yapmış kullanıcının kendi iki adımlı doğrulaması (yönetim paneli => Güvenlik). Misafire kapalı.
 * Akış: setup (QR + secret) => authenticator'daki kodla enable (kurtarma kodları bir kez gösterilir) => girişte kod istenir.
 * Kapatmak ve kurtarma kodlarını yenilemek geçerli bir kod (veya kurtarma kodu) ister: açık kalmış bir oturumu ele geçiren biri 2FA'yı kendiliğinden kapatamasın. Telefonu kaybeden kullanıcı için: DELETE /api/users/{id}/2fa (users.manage).
 */
[ApiController]
[Route("api/me/2fa")]
[Authorize(Policy = GuestAccess.NotGuestPolicy)]
public sealed class TwoFactorController(AppDbContext db, TwoFactorService twoFactor, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<TwoFactorStatusResponse>> Get(CancellationToken cancellationToken) =>
        await CurrentUserAsync(cancellationToken) is { } user ? TwoFactorService.Status(user) : NotFound();

    [HttpPost("setup")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<TwoFactorSetupResponse>> Setup(CancellationToken cancellationToken)
    {
        if (await CurrentUserAsync(cancellationToken) is not { } user)
            return NotFound();

        if (user.TwoFactorEnabled)
            return Problem(statusCode: StatusCodes.Status409Conflict, detail: Lang.T(
                "İki adımlı doğrulama zaten açık. Yeniden kurmak için önce kapatın.", "Two-factor authentication is already on. Turn it off first to set it up again.",
                "Die Zwei-Faktor-Authentifizierung ist bereits aktiv. Schalte sie zuerst aus, um sie neu einzurichten."));

        var setup = twoFactor.Setup(user);
        await db.SaveChangesAsync(cancellationToken);

        return setup;
    }

    [HttpPost("enable")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<TwoFactorRecoveryCodesResponse>> Enable(TwoFactorCodeRequest request, CancellationToken cancellationToken)
    {
        if (await CurrentUserAsync(cancellationToken) is not { } user)
            return NotFound();

        var codes = twoFactor.Enable(user, request.Code, clock.GetLocalNow());
        if (codes is null)
            return InvalidCode();

        await db.SaveChangesAsync(cancellationToken);

        return new TwoFactorRecoveryCodesResponse(codes);
    }

    [HttpPost("disable")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<IActionResult> Disable(TwoFactorCodeRequest request, CancellationToken cancellationToken)
    {
        if (await CurrentUserAsync(cancellationToken) is not { } user)
            return NotFound();

        // Admin için 2FA zorunlu; kapatılamaz. (Telefonu kaybeden Admin'in 2FA'sını başka bir yönetici sıfırlar.)
        if (await db.Users.Where(x => x.Id == user.Id).AnyAsync(AdminGuard.IsAdmin, cancellationToken))
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T(
                "Yönetici hesaplarında iki adımlı doğrulama zorunludur; kapatılamaz.",
                "Two-step verification is mandatory for admin accounts and cannot be turned off.",
                "Für Administratorkonten ist die Zwei-Faktor-Authentifizierung Pflicht und kann nicht ausgeschaltet werden."));

        if (!twoFactor.VerifyCode(user, request.Code, clock.GetLocalNow()))
            return InvalidCode();

        TwoFactorService.Disable(user);
        await db.SaveChangesAsync(cancellationToken);

        return NoContent();
    }

    [HttpPost("recovery-codes")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<TwoFactorRecoveryCodesResponse>> RegenerateRecoveryCodes(TwoFactorCodeRequest request, CancellationToken cancellationToken)
    {
        if (await CurrentUserAsync(cancellationToken) is not { } user)
            return NotFound();

        if (!twoFactor.VerifyCode(user, request.Code, clock.GetLocalNow()))
            return InvalidCode();

        var codes = TwoFactorService.NewRecoveryCodes(user);
        await db.SaveChangesAsync(cancellationToken);

        return new TwoFactorRecoveryCodesResponse(codes);
    }

    private async Task<User?> CurrentUserAsync(CancellationToken cancellationToken) =>
        User.GetUserId() is { } id ? await db.Users.FirstOrDefaultAsync(x => x.Id == id, cancellationToken) : null;

    private ObjectResult InvalidCode() => Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T(
        "Doğrulama kodu hatalı. Authenticator uygulamasındaki güncel 6 haneli kodu girin.",
        "The verification code is incorrect. Enter the current 6-digit code from your authenticator app.",
        "Der Bestätigungscode ist falsch. Gib den aktuellen 6-stelligen Code aus deiner Authenticator-App ein."));
}