using MatchForecast.Models.Common;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Guest;
using MatchForecast.Api.Services.Security;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Controllers;

/*
 * Kimlik bilgileri query string yerine body'de taşınır (POST): URL'ler sunucu/proxy erişim loglarına ve tarayıcı geçmişine düşer, body ise LoggingMiddleware'de "password"/"refreshToken" alanları maskelenerek loglanır.
 */
[ApiController]
[Route("api/auth")]
[AllowAnonymous] // Fallback policy tüm endpoint'leri korur; token almak için bu controller açık kalmalı.
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)] // Token yanıtları tarayıcı/proxy cache'ine düşmesin.
public sealed class AuthController(AuthService auth, GoogleIdTokenValidator google, IOptions<AuthOptions> authOptions) : ControllerBase
{
    /// <summary>
    /// Frontend'in giriş ekranı için ayarlar (ör. Google Client ID; boşsa Google butonu gösterilmez).
    /// Varsayılan dil ve misafir ligi isteğin geldiği ülkeye göredir (GuestAccess.DefaultLang, LeagueFor).
    /// </summary>
    /// <param name="cancellationToken">İptal belirteci.</param>
    /// <returns>Giriş ekranı ayarları.</returns>
    [HttpGet("config")]
    public async Task<ActionResult<AuthConfigResponse>> GetConfig(CancellationToken cancellationToken)
    {
        var clientId = authOptions.Value.GoogleClientId;

        return new AuthConfigResponse(string.IsNullOrWhiteSpace(clientId) ? null : clientId, await auth.IsGuestLoginEnabledAsync(cancellationToken),
            GuestAccess.DefaultLang(HttpContext), GuestAccess.LeagueFor(HttpContext).Key);
    }

    /// <summary>
    /// Kullanıcı adı ve şifre ile access token + refresh token üretir. Hesapta iki adımlı doğrulama açıksa token yerine TwoFactorChallengeResponse döner (kod POST /api/auth/2fa ile gönderilir). Hesap kilitliyse 423.
    /// </summary>
    [HttpPost("token")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)] // IP başına dakikada en fazla TokenPermitLimit deneme; şifre denemeye karşı da koruma.
    public async Task<IActionResult> GetToken(GetTokenRequest request, CancellationToken cancellationToken) =>
        ToResult(await auth.LoginAsync(request.Username, request.Password, cancellationToken),
            Lang.T("Kullanıcı adı veya şifre hatalı.", "Incorrect user name or password.", "Benutzername oder Passwort ist falsch."));

    /// <summary>
    /// Giriş ikinci adımı: şifre adımının verdiği twoFactorToken + authenticator kodu (veya kurtarma kodu).
    /// </summary>
    [HttpPost("2fa")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<IActionResult> TwoFactor(TwoFactorLoginRequest request, CancellationToken cancellationToken) =>
        ToResult(await auth.CompleteTwoFactorAsync(request.TwoFactorToken, request.Code, cancellationToken),
            Lang.T("Doğrulama kodu hatalı veya giriş adımının süresi doldu.", "The verification code is incorrect or the sign-in step has expired.",
                "Der Bestätigungscode ist falsch oder der Anmeldeschritt ist abgelaufen."));

    // Giriş sonucu => HTTP: token veya 2FA challenge 200, kilitli 423, silinmiş hesap 410 (kayıt ekranı bu ad / e-postayla açılır), diğer her şey 401 (sebep sızdırılmaz).
    private IActionResult ToResult(LoginOutcome outcome, string failedMessage)
    {
        if (outcome.Token is not null)
            return Ok(outcome.Token);

        if (outcome.Challenge is not null)
            return Ok(outcome.Challenge);

        if (outcome.Deleted is { } deleted)
        {
            var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, StatusCodes.Status410Gone, detail: Lang.T(
                "Bu hesap silinmiş. Aynı e-postayla kayıt olarak hesabını yeniden açabilirsin.",
                "This account has been deleted. Sign up again with the same e-mail to reopen it.",
                "Dieses Konto wurde gelöscht. Registriere dich mit derselben E-Mail-Adresse erneut, um es wieder zu öffnen."));
            problem.Extensions["accountDeleted"] = true;
            problem.Extensions["userName"] = deleted.UserName;
            problem.Extensions["email"] = deleted.Email;

            return new ObjectResult(problem) { StatusCode = StatusCodes.Status410Gone };
        }

        if (outcome.LockedUntil is { } until)
        {
            var at = until.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

            return Problem(statusCode: StatusCodes.Status423Locked, detail: Lang.T(
                $"Çok fazla hatalı deneme yapıldı. Hesap {at}'e kadar kilitlendi; sonra tekrar deneyin.",
                $"Too many failed attempts. The account is locked until {at}; try again later.",
                $"Zu viele Fehlversuche. Das Konto ist bis {at} gesperrt; versuche es danach erneut."));
        }

        return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: failedMessage);
    }

    /// <summary>
    /// Refresh token ile yeni access token + yeni refresh token alır. Gönderilen refresh token geçersiz olur.
    /// </summary>
    [HttpPost("refresh")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<TokenResponse>> Refresh(RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        var token = await auth.RefreshAsync(request.RefreshToken, cancellationToken);
        if (token is null)
            return Problem(statusCode: StatusCodes.Status401Unauthorized, detail: Lang.T("Oturumun süresi doldu, tekrar giriş yapın.", "Your session has expired, please sign in again.",
                "Deine Sitzung ist abgelaufen, bitte melde dich erneut an."));

        return token;
    }

    /// <summary>
    /// Kaydın 1. adımı: bilgileri kontrol eder ve e-postaya 6 haneli kod gönderir (Auth:RegistrationCodeMinutes, 3 dk).
    /// Kullanıcı henüz oluşturulmaz. 202 + kodun son geçerlilik anı; ad / e-posta alınmışsa 409, geçici e-posta ya da gönderim hatasında 400.
    /// </summary>
    [HttpPost("register")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<RegistrationPendingResponse>> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var (pending, error, conflict) = await auth.StartRegistrationAsync(request, cancellationToken);
        if (pending is null)
            return Problem(statusCode: conflict ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest, detail: error);

        return Accepted(pending);
    }

    /// <summary>
    /// Kaydın 2. adımı: kod doğruysa hesabı açar (e-postası doğrulanmış) ve giriş yapar. Hatalı / süresi dolmuş kodda 400.
    /// </summary>
    [HttpPost("register/verify")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<TokenResponse>> VerifyRegistration(VerifyRegistrationRequest request, CancellationToken cancellationToken)
    {
        var (token, error) = await auth.CompleteRegistrationAsync(request, cancellationToken);
        if (token is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: error);

        return token;
    }

    /// <summary>
    /// Şifresiz misafir girişi ("Misafir olarak devam et"). Misafir kullanıcısı yoksa 404.
    /// </summary>
    [HttpPost("guest")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<TokenResponse>> Guest(CancellationToken cancellationToken)
    {
        var token = await auth.GuestLoginAsync(cancellationToken);
        if (token is null)
            return Problem(statusCode: StatusCodes.Status404NotFound, detail: Lang.T("Misafir girişi şu an kapalı.", "Guest sign-in is currently disabled.", "Die Gastanmeldung ist derzeit deaktiviert."));

        return token;
    }

    /// <summary>
    /// Google ile giriş: Google Identity Services butonunun verdiği ID token doğrulanır, bizim token çiftimiz döner.
    /// İki adımlı doğrulama açıksa token yerine TwoFactorChallengeResponse döner.
    /// </summary>
    [HttpPost("google")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<IActionResult> Google(GoogleLoginRequest request, CancellationToken cancellationToken)
    {
        var googleUser = await google.ValidateAsync(request.IdToken, cancellationToken);
        var outcome = googleUser is null ? LoginOutcome.Failed : await auth.GoogleLoginAsync(googleUser, cancellationToken);

        return ToResult(outcome, Lang.T("Google ile giriş yapılamadı.", "Google sign-in failed.", "Die Anmeldung mit Google ist fehlgeschlagen."));
    }

    /// <summary>
    /// Şifre sıfırlama bağlantısı gönderir. E-posta kayıtlı olsun olmasın 204 döner.
    /// </summary>
    [HttpPost("forgot-password")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        await auth.RequestPasswordResetAsync(request.Email, cancellationToken);

        return NoContent();
    }

    /// <summary>
    /// E-postadaki bağlantının token'ı ile yeni şifre belirler; tüm açık oturumlar kapanır.
    /// </summary>
    [HttpPost("reset-password")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        if (!await auth.ResetPasswordAsync(request.Token, request.Password, cancellationToken))
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: Lang.T("Bağlantı geçersiz veya süresi dolmuş. Yeni bir sıfırlama bağlantısı isteyin.", "The link is invalid or has expired. Request a new reset link.",
                "Der Link ist ungültig oder abgelaufen. Fordere einen neuen Link an."));

        return NoContent();
    }

    /// <summary>
    /// SMS ile şifre kurtarmanın 1. adımı (yalnızca kurtarma telefonu doğrulanmış yöneticiler): e-posta ve numara eşleşirse numaraya kod gider.
    /// Hesap olsun olmasın aynı 202 yanıtı döner; numara biçimi geçersizse 400.
    /// </summary>
    /// <param name="request">E-posta ve numara</param>
    /// <param name="phones">Telefon doğrulama servisi</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Kodun gittiği numaranın maskeli hali ve son geçerlilik anı</returns>
    [HttpPost("phone-recovery")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<PhoneCodeSentResponse>> PhoneRecovery(PhoneRecoveryRequest request, [FromServices] PhoneVerificationService phones,
        CancellationToken cancellationToken)
    {
        var sent = await phones.StartRecoveryAsync(request.Email, request.Phone, cancellationToken);
        if (sent is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: PhoneVerificationService.InvalidPhoneMessage);

        return Accepted(sent);
    }

    /// <summary>
    /// SMS ile şifre kurtarmanın 2. adımı: kod doğruysa şifre sıfırlama token'ı döner (POST /api/auth/reset-password ile kullanılır).
    /// </summary>
    /// <param name="request">E-posta ve SMS kodu</param>
    /// <param name="phones">Telefon doğrulama servisi</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Şifre sıfırlama token'ı ya da 400</returns>
    [HttpPost("phone-recovery/verify")]
    [EnableRateLimiting(RateLimitOptions.TokenPolicy)]
    public async Task<ActionResult<PhoneRecoveryResponse>> PhoneRecoveryVerify(PhoneRecoveryVerifyRequest request,
        [FromServices] PhoneVerificationService phones, CancellationToken cancellationToken)
    {
        var (resetToken, error) = await phones.VerifyRecoveryAsync(request.Email, request.Code, cancellationToken);
        if (resetToken is null)
            return Problem(statusCode: StatusCodes.Status400BadRequest, detail: error);

        return new PhoneRecoveryResponse(resetToken);
    }

    /// <summary>
    /// Çıkış: refresh token'ı iptal eder. Access token süresi dolana kadar geçerli kalır (kısa ömürlüdür).
    /// </summary>
    [HttpPost("revoke")]
    public async Task<IActionResult> Revoke(RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        await auth.RevokeAsync(request.RefreshToken, cancellationToken);

        return NoContent();
    }
}