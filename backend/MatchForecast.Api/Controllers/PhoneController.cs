using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Security;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Common;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Api.Controllers;

/*
 * Yöneticinin kendi kurtarma telefonu (yönetim paneli => Güvenlik). Her yönetici yalnızca kendi numarasını görür (maskeli) ve değiştirir: uçlar "me" altındadır, kullanıcı id'si token'dan gelir; kullanıcı listesi / UserResponse numarayı içermez.
 * Yalnızca Admin rolü token'da olan (2FA'yı tamamlamış) yönetici. Silme ucu yoktur (gerekirse DB'den).
 * Akış: POST (numara => SMS kodu) => POST verify (kod doğruysa users.telephone güncellenir). Ayrıntılar: PhoneVerificationService.
 */
[ApiController]
[Route("api/me/phone")]
[Authorize(Policy = GuestAccess.NotGuestPolicy)]
public sealed class PhoneController(AppDbContext db, PhoneVerificationService phones) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PhoneStatusResponse>> Get(CancellationToken cancellationToken)
    {
        if (await CurrentAdminAsync(cancellationToken) is not { } user)
            return Forbidden();

        return await phones.StatusAsync(user, cancellationToken);
    }

    [HttpPost]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<PhoneCodeSentResponse>> Start(PhoneRequest request, CancellationToken cancellationToken)
    {
        if (await CurrentAdminAsync(cancellationToken) is not { } user)
            return Forbidden();

        var (sent, error, status) = await phones.StartChangeAsync(user, request.Phone, cancellationToken);
        if (sent is null)
            return Problem(statusCode: status, detail: error);

        return Accepted(sent);
    }

    [HttpPost("verify")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<PhoneStatusResponse>> Verify(PhoneCodeRequest request, CancellationToken cancellationToken)
    {
        if (await CurrentAdminAsync(cancellationToken) is not { } user)
            return Forbidden();

        if (await phones.VerifyChangeAsync(user, request.Code, cancellationToken) is { } error)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: error);

        return await phones.StatusAsync(user, cancellationToken);
    }

    // Admin rolü token'da yoksa (2FA tamamlanmamış ya da yönetici değil) null.
    private async Task<User?> CurrentAdminAsync(CancellationToken cancellationToken) =>
        User.IsInRole(RoleNames.Admin) && User.GetUserId() is { } id
            ? await db.Users.FirstOrDefaultAsync(x => x.Id == id && x.IsActive && !x.IsDeleted, cancellationToken)
            : null;

    private ObjectResult Forbidden() => Problem(statusCode: StatusCodes.Status403Forbidden, detail: Lang.T(
        "Kurtarma telefonu yalnızca yönetici hesaplarında kullanılabilir.", "A recovery phone is only available for admin accounts."));
}