using MatchForecast.Models.Common;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Text.RegularExpressions;
using MatchForecast.Api.Options;
using MatchForecast.Infrastructure.Email;
using MatchForecast.Api.Services.Forecast;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using MatchForecast.Models.Request;
using MatchForecast.Models.Response;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Security;

/*
 * Kullanıcı adı/şifre ile giriş, refresh token rotasyonu ve iptali.
 * - Refresh token 64 byte kriptografik rastgele değerdir; DB'de yalnızca SHA-256 hash'i tutulur (DB sızsa da token'lar kullanılamaz).
 * - Her yenilemede eski token iptal edilir, yenisi verilir (rotation). İptal edilmiş bir token tekrar gelirse token çalınmış olabilir: kullanıcının tüm aktif refresh token'ları iptal edilir ve yeniden giriş gerekir (reuse detection).
 * - Başarısız durumlarda null döner; çağıran tek tip 401 verir, sebebi (kullanıcı yok / şifre yanlış / pasif) dışarı sızmaz.
 * - Kayıt (e-posta koduyla iki adımlı), Google ile giriş ve şifre sıfırlama da burada; hepsi sonunda aynı token çiftini üretir.
 * - Giriş kilitleme (kullanıcı adı bazında): art arda Auth:MaxFailedLoginAttempts hatalı şifre veya doğrulama kodu => Auth:LockoutMinutes boyunca giriş yapılamaz (kilitliyken şifre doğru olsa da). Tam başarılı girişte sayaç sıfırlanır.
 *   IP başına rate limit farklı IP'lerden aynı hesaba yapılan denemeleri durduramadığı için. Bedeli: biri bilerek hatalı deneyerek bir hesabı 15 dk kilitleyebilir (Cloudflare rate limit kuralı bunu azaltır).
 * - Silinmiş hesap (User.IsDeleted, yumuşak silme): şifre (veya Google) doğru olsa da giriş yapılmaz; LoginOutcome.Deleted döner ve kullanıcı kayıt ekranına yönlendirilir. Aynı e-postayla kayıt hesabı geri açar (CompleteRegistrationAsync).
 *   Durum yalnızca şifre doğruysa söylenir: yanlış şifreyle hesabın silinmiş olduğu anlaşılmaz.
 * - İki adımlı doğrulama açıksa şifre (veya Google) doğru olduğunda token yerine kısa ömürlü challenge döner; token CompleteTwoFactorAsync'te kodla verilir. Şifre adımı sayacı sıfırlamaz: aksi halde şifreyi bilen biri her seferinde sayacı sıfırlayıp kod denemeye devam edebilirdi.
 */
public sealed partial class AuthService(
    AppDbContext db,
    JwtTokenService jwt,
    PermissionResolver permissionResolver,
    IPasswordHasher<User> hasher,
    IOptions<JwtOptions> options,
    IOptions<AuthOptions> authOptions,
    IEmailSender emailSender,
    TwoFactorService twoFactor,
    ILogger<AuthService> logger,
    TimeProvider clock)
{
    public const string GoogleProvider = "Google";

    // Kullanıcı bulunamadığında da bir hash doğrulaması yapılır; yanıt süresinden kullanıcı adının var olup olmadığı anlaşılmasın.
    private static readonly string DummyPasswordHash = new PasswordHasher<User>().HashPassword(new User(), "dummy-password");

    public async Task<LoginOutcome> LoginAsync(string userName, string password, CancellationToken cancellationToken)
    {
        var normalized = userName.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(x => x.UserName == normalized, cancellationToken);

        if (user?.PasswordHash is null)
        {
            hasher.VerifyHashedPassword(new User(), DummyPasswordHash, password);

            return LoginOutcome.Failed;
        }

        // Kilitliyken şifre denenmez (doğru şifre de kilidi açmaz); süre farkı olmasın diye yine bir doğrulama yapılır.
        if (LockedUntil(user) is { } lockedUntil)
        {
            hasher.VerifyHashedPassword(new User(), DummyPasswordHash, password);

            return new LoginOutcome(LockedUntil: lockedUntil);
        }

        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
            return await RegisterFailureAsync(user, cancellationToken);

        if (!user.IsActive)
            return LoginOutcome.Failed;

        if (user.IsDeleted)
            return LoginOutcome.DeletedAccount(user);

        // Hash algoritması/iterasyon sayısı güncellendiyse şifre yeni ayarlarla tekrar hash'lenir.
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = hasher.HashPassword(user, password);

        return await FirstFactorPassedAsync(user, cancellationToken);
    }

    /*
     * Giriş ikinci adımı: challenge token + authenticator kodu (veya kurtarma kodu). Hatalı kod da kilitleme sayacına eklenir. Challenge geçersiz/süresi dolmuşsa Failed (kullanıcı şifre adımına döner).
     */
    public async Task<LoginOutcome> CompleteTwoFactorAsync(string twoFactorToken, string code, CancellationToken cancellationToken)
    {
        if (twoFactor.ReadChallenge(twoFactorToken, clock.GetLocalNow()) is not { } userId)
            return LoginOutcome.Failed;

        var user = await db.Users.FirstOrDefaultAsync(x => x.Id == userId, cancellationToken);
        if (user is null || !user.IsActive || user.IsDeleted || !user.TwoFactorEnabled)
            return LoginOutcome.Failed;

        if (LockedUntil(user) is { } lockedUntil)
            return new LoginOutcome(LockedUntil: lockedUntil);

        if (!twoFactor.VerifyCode(user, code, clock.GetLocalNow()))
            return await RegisterFailureAsync(user, cancellationToken);

        ResetFailures(user);
        user.LastLoginAt = clock.GetLocalNow().DateTime;

        return new LoginOutcome(await IssueTokensAsync(user, cancellationToken));
    }

    // Şifre (veya Google) doğru: 2FA açıksa challenge (değişiklikler, ör. yeni hash, kaydedilir), değilse token.
    private async Task<LoginOutcome> FirstFactorPassedAsync(User user, CancellationToken cancellationToken)
    {
        if (user.TwoFactorEnabled)
        {
            await db.SaveChangesAsync(cancellationToken);

            return new LoginOutcome(Challenge: twoFactor.CreateChallenge(user, clock.GetLocalNow()));
        }

        ResetFailures(user);
        user.LastLoginAt = clock.GetLocalNow().DateTime;

        return new LoginOutcome(await IssueTokensAsync(user, cancellationToken));
    }

    private DateTime? LockedUntil(User user) =>
        user.LockoutEndAt is { } end && end > clock.GetLocalNow().DateTime ? end : null;

    // Hatalı şifre/kod: sayaç artar; sınıra ulaşınca hesap kilitlenir ve sayaç sıfırlanır (kilit bitince yeniden 5 hak).
    private async Task<LoginOutcome> RegisterFailureAsync(User user, CancellationToken cancellationToken)
    {
        var opt = authOptions.Value;
        if (opt.MaxFailedLoginAttempts <= 0 || opt.LockoutMinutes <= 0)
            return LoginOutcome.Failed;

        user.FailedLoginCount++;
        DateTime? lockedUntil = null;
        if (user.FailedLoginCount >= opt.MaxFailedLoginAttempts)
        {
            lockedUntil = clock.GetLocalNow().DateTime.AddMinutes(opt.LockoutMinutes);
            user.LockoutEndAt = lockedUntil;
            user.FailedLoginCount = 0;
            logger.LogWarning("User {UserId} locked out until {Until} after {Count} failed sign-in attempts.",
                user.Id, lockedUntil, opt.MaxFailedLoginAttempts);
        }

        await db.SaveChangesAsync(cancellationToken);

        return lockedUntil is null ? LoginOutcome.Failed : new LoginOutcome(LockedUntil: lockedUntil);
    }

    private static void ResetFailures(User user)
    {
        user.FailedLoginCount = 0;
        user.LockoutEndAt = null;
    }

    /*
     * Şifresiz misafir girişi: Guest rolündeki aktif kullanıcı (GuestUserBootstrapper ile oluşturulur) için token üretilir.
     * Herkes aynı misafir hesabını kullanır; kısıtlar API'de Guest rolüne göre uygulanır (bkz. GuestAccess).
     */
    public async Task<TokenResponse?> GuestLoginAsync(CancellationToken cancellationToken)
    {
        var guest = await FindGuestQuery().FirstOrDefaultAsync(cancellationToken);
        if (guest is null)
            return null;

        guest.LastLoginAt = clock.GetLocalNow().DateTime;

        return await IssueTokensAsync(guest, cancellationToken);
    }

    public Task<bool> IsGuestLoginEnabledAsync(CancellationToken cancellationToken) => FindGuestQuery().AnyAsync(cancellationToken);

    private IQueryable<User> FindGuestQuery() =>
        db.Users.Where(x => x.IsActive && !x.IsDeleted && x.UserRoles.Any(r => r.Role.Name == RoleNames.Guest)).OrderBy(x => x.Id);

    public async Task<TokenResponse?> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var hash = Hash(refreshToken);
        var stored = await db.RefreshTokens.Include(x => x.User).FirstOrDefaultAsync(x => x.TokenHash == hash, cancellationToken);

        if (stored is null)
            return null;

        if (stored.RevokedAt is not null)
        {
            // Misafir hesabı herkesin paylaştığı tek hesap: toplu iptal o an girişli tüm misafirleri düşürürdü.
            // Bu yüzden misafirde yalnızca gelen token reddedilir (zaten iptal edilmiş), diğer oturumlara dokunulmaz.
            if (await db.UserRoles.AnyAsync(x => x.UserId == stored.UserId && x.Role.Name == RoleNames.Guest, cancellationToken))
            {
                logger.LogInformation("Misafir hesabında iptal edilmiş refresh token tekrar kullanıldı; yalnızca bu istek reddedildi.");

                return null;
            }

            logger.LogWarning("İptal edilmiş refresh token tekrar kullanıldı; kullanıcının tüm oturumları kapatılıyor. UserId: {UserId}", stored.UserId);
            await RevokeAllAsync(stored.UserId, cancellationToken);

            return null;
        }

        if (stored.ExpiresAt <= clock.GetLocalNow().DateTime || !stored.User.IsActive || stored.User.IsDeleted)
            return null;

        stored.RevokedAt = clock.GetLocalNow().DateTime;

        return await IssueTokensAsync(stored.User, cancellationToken, replaced: stored);
    }

    // Çıkış: verilen refresh token iptal edilir. Token bulunamasa da hata verilmez (çağırana bilgi sızmasın).
    public async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var hash = Hash(refreshToken);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(x => x.TokenHash == hash, cancellationToken);
        if (stored is null || stored.RevokedAt is not null)
            return;

        stored.RevokedAt = clock.GetLocalNow().DateTime;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Kullanıcının kendi hesabını siler (yumuşak silme): satır kalır, IsDeleted ve DeletedAt yazılır.
    /// </summary>
    /// <remarks>
    /// - Tüm oturumlar kapatılır (refresh token'lar iptal).
    /// - Hesaba bağlı her şey silinir: favori ligler ve maçlar, bildirim abonelikleri ve tercihleri, Google bağlantısı, şifre sıfırlama bağlantıları, roller ve gruplar, iki adımlı doğrulama, kurtarma telefonu.
    /// - Yalnızca satır (kullanıcı adı, e-posta, tarihler) kalır; aynı e-postayla yeniden kayıt hesabı yepyeni bir hesap gibi geri açar (CompleteRegistrationAsync).
    /// - Misafir hesabı (ortak hesap) ve sistemde kalan son aktif Admin silinemez.
    /// </remarks>
    /// <param name="userId">Hesabı silinecek (isteği yapan) kullanıcı</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>null: silindi; değilse kullanıcıya gösterilecek hata metni</returns>
    public async Task<string?> DeleteAccountAsync(int userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.FirstOrDefaultAsync(x => x.Id == userId && !x.IsDeleted, cancellationToken);
        if (user is null)
            return Lang.T("Hesap bulunamadı.", "Account not found.", "Konto nicht gefunden.");

        if (await db.UserRoles.AnyAsync(x => x.UserId == userId && x.Role.Name == RoleNames.Guest, cancellationToken))
            return Lang.T("Misafir hesabı silinemez.", "The guest account cannot be deleted.");

        var isAdmin = await db.Users.Where(x => x.Id == userId).AnyAsync(AdminGuard.IsAdmin, cancellationToken);
        if (isAdmin && !await db.Users.Where(x => x.Id != userId && x.IsActive && !x.IsDeleted).AnyAsync(AdminGuard.IsAdmin, cancellationToken))
            return AdminGuard.LastAdminMessage;

        var now = clock.GetLocalNow().DateTime;
        user.IsDeleted = true;
        user.DeletedAt = now;
        user.UpdatedAt = now;
        user.DisplayName = null;
        user.LineupNotificationsOff = false;
        user.KickoffNotificationsOff = false;
        user.GoalNotificationsOff = false;
        user.RedCardNotificationsOff = false;
        user.FullTimeNotificationsOff = false;
        user.HalfTimeNotificationsOn = false;
        ResetTwoFactor(user);
        user.Telephone = null;
        user.TelephoneHint = null;
        user.TelephoneVerified = false;
        db.PhoneVerifications.RemoveRange(await db.PhoneVerifications.Where(x => x.UserId == userId).ToListAsync(cancellationToken));
        db.PushSubscriptions.RemoveRange(await db.PushSubscriptions.Where(x => x.UserId == userId).ToListAsync(cancellationToken));
        db.UserFavoriteLeagues.RemoveRange(await db.UserFavoriteLeagues.Where(x => x.UserId == userId).ToListAsync(cancellationToken));
        db.MatchFavorites.RemoveRange(await db.MatchFavorites.Where(x => x.UserId == userId).ToListAsync(cancellationToken));
        db.UserLogins.RemoveRange(await db.UserLogins.Where(x => x.UserId == userId).ToListAsync(cancellationToken));
        db.PasswordResetTokens.RemoveRange(await db.PasswordResetTokens.Where(x => x.UserId == userId).ToListAsync(cancellationToken));
        db.UserRoles.RemoveRange(await db.UserRoles.Where(x => x.UserId == userId).ToListAsync(cancellationToken));
        db.UserGroups.RemoveRange(await db.UserGroups.Where(x => x.UserId == userId).ToListAsync(cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        await RevokeAllAsync(userId, cancellationToken);
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("Account deleted by its owner (soft delete). UserId: {UserId}", userId);

        return null;
    }

    // Şifre değişimi, kullanıcı pasife alınması veya token çalınması şüphesinde kullanıcının tüm oturumlarını kapatır.
    // Kullanıcı başına aktif token sayısı az olduğu için yükleyip güncellemek yeterli (ExecuteUpdate testlerdeki bellek içi DB'de yok).
    public async Task RevokeAllAsync(int userId, CancellationToken cancellationToken)
    {
        var active = await db.RefreshTokens.Where(x => x.UserId == userId && x.RevokedAt == null).ToListAsync(cancellationToken);
        foreach (var token in active)
            token.RevokedAt = clock.GetLocalNow().DateTime;

        await db.SaveChangesAsync(cancellationToken);
    }

    /*
     * Kayıt iki adımlıdır; e-posta doğrulanmadan kullanıcı oluşmaz.
     * 1) StartRegistrationAsync: bilgiler kontrol edilir (kullanıcı adı / e-posta boşta mı, geçici e-posta servisi mi), şifre hash'lenir ve 6 haneli kodun hash'iyle birlikte Auth:RegistrationCodeMinutes (3) dakikalığına veritabanına (pending_registrations) yazılır; kod e-postayla gönderilir. Aynı e-postayla yeniden başlatmak yeni kod üretir, eskisi geçersiz olur.
     * 2) CompleteRegistrationAsync: kod doğruysa kullanıcı "User" rolüyle ve EmailConfirmed=true açılır, giriş yapılır.
     *    E-posta silinmiş bir hesaba aitse yeni satır açılmaz, o hesap geri açılır (Reactivate): bilgiler kayıt formundan, CreatedAt kayıt anı, FirstCreatedAt ilk kayıttaki gibi kalır.
     *    Süre dolmuşsa ya da RegistrationMaxAttempts yanlış denemeden sonra bekleyen kayıt silinir; kayıt baştan yapılır.
     * Bekleyen kayıt veritabanındadır: Redis kesintisinden etkilenmez ve API'nin hangi örneğine gelindiği önemli değildir.
     */
    public const int RegistrationMaxAttempts = 5;

    public async Task<(RegistrationPendingResponse? Pending, string? Error, bool Conflict)> StartRegistrationAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        var userName = request.UserName.Trim().ToLowerInvariant();
        var email = request.Email.Trim().ToLowerInvariant();

        if (DisposableEmailDomains.IsDisposable(email))
            return (null, Lang.T("Geçici e-posta adresleriyle kayıt olunamaz; kalıcı bir adres kullanın.",
                "Disposable e-mail addresses cannot be used; please use a permanent address.",
                "Wegwerf-E-Mail-Adressen sind nicht erlaubt; bitte verwende eine dauerhafte Adresse."), false);

        if (await TakenErrorAsync(userName, email, cancellationToken) is { } taken)
            return (null, taken, true);

        var minutes = Math.Max(1, authOptions.Value.RegistrationCodeMinutes);
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var expiresAt = clock.GetUtcNow().AddMinutes(minutes);
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim();

        // Aynı e-postayla bekleyen kayıt varsa yeni kodla güncellenir (eski kod geçersiz olur).
        var pending = await db.PendingRegistrations.FirstOrDefaultAsync(x => x.Email == email, cancellationToken);
        if (pending is null)
            db.PendingRegistrations.Add(pending = new PendingRegistration { Email = email });

        pending.UserName = userName;
        pending.DisplayName = displayName;
        pending.PasswordHash = hasher.HashPassword(new User { UserName = userName }, request.Password);
        pending.CodeHash = Hash(code);
        pending.Attempts = 0;
        pending.CreatedAt = clock.GetLocalNow().DateTime;
        pending.ExpiresAt = clock.GetLocalNow().DateTime.AddMinutes(minutes);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // Aynı e-postayla eşzamanlı iki başlatma; kod gönderilmez (doğrulama zaten başarısız olurdu).
            logger.LogWarning(ex, "Bekleyen kayıt yazılamadı. UserName: {UserName}", userName);
            db.ChangeTracker.Clear();

            return (null, Lang.T("Kayıt şu an yapılamıyor; biraz sonra tekrar deneyin.", "Sign-up is unavailable right now; please try again later.",
                "Die Registrierung ist gerade nicht möglich; bitte versuche es später erneut."), false);
        }

        // Kod e-postası beklenerek gönderilir: gönderilemezse kullanıcı hemen hata görür (kodsuz bekleyip süresini doldurmaz).
        var name = WebUtility.HtmlEncode(displayName ?? userName);
        var subject = Lang.T($"Maç Analiz doğrulama kodu: {code}", $"Match Forecast verification code: {code}", $"Spielanalyse Bestätigungscode: {code}");
        var body = Lang.T(
            $"""
                <p>Merhaba {name},</p>
                <p>Maç Analiz doğrulama kodun:</p>
                <p style="font-size:24px;font-weight:700;letter-spacing:4px">{code}</p>
                <p>Kod {minutes} dakika geçerlidir. Kayıt olmaya çalışan sen değilsen bu e-postayı yok sayabilirsin; hesap açılmaz.</p>
                """,
            $"""
                <p>Hello {name},</p>
                <p>Your Match Forecast verification code is:</p>
                <p style="font-size:24px;font-weight:700;letter-spacing:4px">{code}</p>
                <p>The code is valid for {minutes} minutes. If you did not try to sign up, you can ignore this e-mail; no account will be created.</p>
                """,
            $"""
                <p>Hallo {name},</p>
                <p>dein Spielanalyse-Bestätigungscode lautet:</p>
                <p style="font-size:24px;font-weight:700;letter-spacing:4px">{code}</p>
                <p>Der Code ist {minutes} Minuten gültig. Wenn du dich nicht registrieren wolltest, kannst du diese E-Mail ignorieren; es wird kein Konto erstellt.</p>
                """);
        try
        {
            await emailSender.SendAsync([email], subject, body, isHtml: true, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Kayıt doğrulama e-postası gönderilemedi. UserName: {UserName}", userName);
            db.PendingRegistrations.Remove(pending);
            await db.SaveChangesAsync(CancellationToken.None);

            return (null, Lang.T("Doğrulama e-postası gönderilemedi; e-posta adresini kontrol edip tekrar deneyin.",
                "The verification e-mail could not be sent; check the address and try again.",
                "Die Bestätigungs-E-Mail konnte nicht gesendet werden; prüfe die Adresse und versuche es erneut."), false);
        }

        return (new RegistrationPendingResponse(email, expiresAt, CodeLength: 6), null, false);
    }

    public async Task<(TokenResponse? Token, string? Error)> CompleteRegistrationAsync(VerifyRegistrationRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var pending = await db.PendingRegistrations.FirstOrDefaultAsync(x => x.Email == email, cancellationToken);
        if (pending is null || pending.ExpiresAt <= clock.GetLocalNow().DateTime)
            return (null, Lang.T("Kodun süresi doldu ya da kayıt bulunamadı. Kayıt formunu yeniden gönderin.",
                "The code has expired or the sign-up was not found. Please submit the sign-up form again.",
                "Der Code ist abgelaufen oder die Registrierung wurde nicht gefunden. Bitte sende das Formular erneut ab."));

        var code = new string(request.Code.Where(char.IsDigit).ToArray());
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(code)), Encoding.ASCII.GetBytes(pending.CodeHash)))
        {
            var attempts = pending.Attempts + 1;
            if (attempts >= RegistrationMaxAttempts)
            {
                db.PendingRegistrations.Remove(pending);
                await db.SaveChangesAsync(cancellationToken);

                return (null, Lang.T("Çok fazla hatalı deneme. Kayıt formunu yeniden gönderin.",
                    "Too many wrong attempts. Please submit the sign-up form again.",
                    "Zu viele Fehlversuche. Bitte sende das Registrierungsformular erneut ab."));
            }

            pending.Attempts = attempts;
            await db.SaveChangesAsync(cancellationToken);

            return (null, Lang.T($"Kod hatalı. Kalan deneme: {RegistrationMaxAttempts - attempts}.",
                $"Wrong code. Attempts left: {RegistrationMaxAttempts - attempts}.",
                $"Falscher Code. Verbleibende Versuche: {RegistrationMaxAttempts - attempts}."));
        }

        // Kod bir kez kullanılır; aynı kodla ikinci istek (çift tıklama) kayıt bulunamadı hatası alır.
        db.PendingRegistrations.Remove(pending);
        await db.SaveChangesAsync(cancellationToken);

        // Kod gönderildikten sonra aynı ad / e-postayla başka biri kaydolmuş olabilir.
        if (await TakenErrorAsync(pending.UserName, pending.Email, cancellationToken) is { } taken)
            return (null, taken);

        var deleted = await db.Users.Include(x => x.UserRoles).FirstOrDefaultAsync(x => x.Email == pending.Email && x.IsDeleted, cancellationToken);
        if (deleted is not null)
        {
            if (!deleted.IsActive)
                return (null, Lang.T("Bu hesap yönetici tarafından kapatılmış.", "This account has been disabled by an administrator.",
                    "Dieses Konto wurde von einem Administrator deaktiviert."));

            await ReactivateAsync(deleted, pending, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            SendWelcomeEmail(deleted, viaGoogle: false);

            return (await IssueTokensAsync(deleted, cancellationToken), null);
        }

        var user = new User
        {
            UserName = pending.UserName,
            Email = pending.Email,
            DisplayName = pending.DisplayName,
            PasswordHash = pending.PasswordHash,
            EmailConfirmed = true,
            LastLoginAt = clock.GetLocalNow().DateTime
        };
        await AddDefaultRoleAsync(user, cancellationToken);
        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(cancellationToken); // Token üretmeden önce kullanıcının Id'si oluşmalı.
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            /*
             * Aynı ad/e-postayla eşzamanlı iki kayıt: ikisi de yukarıdaki kontrolü geçer, ikincisini unique index reddeder.
             * 500 yerine diğer çakışmalarla aynı 409 mesajı döner. Başarısız ekleme scope'ta kalmasın diye temizlenir.
             */
            db.ChangeTracker.Clear();

            return (null, await TakenErrorAsync(pending.UserName, pending.Email, cancellationToken) ?? UserNameTaken);
        }

        SendWelcomeEmail(user, viaGoogle: false);

        return (await IssueTokensAsync(user, cancellationToken), null);
    }

    /*
     * İlk kayıttan sonra hoş geldin e-postası (e-posta kaydı kod doğrulanınca, Google kaydı hesap ilk açıldığında; mevcut hesaba Google bağlamak yeni kayıt sayılmaz). Arka planda gönderilir: SMTP yavaşlığı / hatası kaydı ve girişi bekletmez, hata yalnızca loglanır. Dil, isteği yapan sayfanın dilidir (Accept-Language).
     */
    private void SendWelcomeEmail(User user, bool viaGoogle)
    {
        if (string.IsNullOrWhiteSpace(user.Email))
            return;

        var name = WebUtility.HtmlEncode(user.DisplayName ?? user.UserName);
        var userName = WebUtility.HtmlEncode(user.UserName);
        var baseUrl = authOptions.Value.PasswordResetUrl.TrimEnd('/');
        var site = WebUtility.HtmlEncode($"{baseUrl}/?lang={Lang.Code}");
        var siteText = WebUtility.HtmlEncode(baseUrl.Replace("https://", "").Replace("http://", ""));
        var signIn = viaGoogle
            ? Lang.T("Google hesabınla giriş yapabilirsin.", "You can sign in with your Google account.", "Du kannst dich mit deinem Google-Konto anmelden.")
            : Lang.T($"Kullanıcı adın <b>{userName}</b> ya da e-posta adresinle giriş yapabilirsin.", $"You can sign in with your user name <b>{userName}</b> or your e-mail address.",
                $"Du kannst dich mit deinem Benutzernamen <b>{userName}</b> oder deiner E-Mail-Adresse anmelden.");
        var subject = Lang.T("Maç Analiz'e hoş geldin", "Welcome to Match Forecast", "Willkommen bei Spielanalyse");
        var body = Lang.T(
            $"""
                <p>Merhaba {name},</p>
                <p>Maç Analiz hesabın başarıyla oluşturuldu. Kayıt olduğun için teşekkürler!</p>
                <p>{signIn}</p>
                <p>Her gün popüler maçlar için istatistiğe dayalı tahminleri, canlı skorları, puan durumunu ve oyuncu puanlarını bulabilirsin.</p>
                <p><a href="{site}" style="display:inline-block;padding:10px 18px;border-radius:6px;background:#1e8a55;color:#fff;text-decoration:none;font-weight:700">Maç Analiz'e git</a></p>
                <p>Site adresi: <a href="{site}">{siteText}</a></p>
                <p style="color:#777;font-size:12px">Tahminler olasılık tahminidir; sonuç garantisi vermez ve bahis tavsiyesi değildir. Bu hesabı sen açmadıysan bu e-postayı yanıtlayarak bize bildir.</p>
                """,
            $"""
                <p>Hello {name},</p>
                <p>Your Match Forecast account has been created successfully. Thank you for signing up!</p>
                <p>{signIn}</p>
                <p>Every day you will find statistics-based forecasts for the popular matches, live scores, standings and player ratings.</p>
                <p><a href="{site}" style="display:inline-block;padding:10px 18px;border-radius:6px;background:#1e8a55;color:#fff;text-decoration:none;font-weight:700">Go to Match Forecast</a></p>
                <p>Site address: <a href="{site}">{siteText}</a></p>
                <p style="color:#777;font-size:12px">Forecasts are probability estimates; they do not guarantee results and are not betting advice. If you did not create this account, please reply to this e-mail.</p>
                """,
            $"""
                <p>Hallo {name},</p>
                <p>dein Spielanalyse-Konto wurde erfolgreich erstellt. Danke für deine Registrierung!</p>
                <p>{signIn}</p>
                <p>Jeden Tag findest du hier statistikbasierte Prognosen für die beliebten Spiele, Live-Ergebnisse, Tabellen und Spielerbewertungen.</p>
                <p><a href="{site}" style="display:inline-block;padding:10px 18px;border-radius:6px;background:#1e8a55;color:#fff;text-decoration:none;font-weight:700">Zu Spielanalyse</a></p>
                <p>Adresse: <a href="{site}">{siteText}</a></p>
                <p style="color:#777;font-size:12px">Prognosen sind Wahrscheinlichkeitsschätzungen; sie garantieren keine Ergebnisse und sind keine Wettempfehlung. Wenn du dieses Konto nicht erstellt hast, antworte bitte auf diese E-Mail.</p>
                """);

        // IEmailSender singleton; istek bittikten sonra DbContext'e dokunmadan çalışır.
        var to = user.Email;
        var userId = user.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                await emailSender.SendAsync([to], subject, body, isHtml: true, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Hoş geldin e-postası gönderilemedi. UserId: {UserId}", userId);
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Silinmiş hesabı yeniden kayıt bilgileriyle geri açar.
    /// </summary>
    /// <remarks>
    /// Kullanıcı adı, görünen ad ve şifre kayıt formundan gelir; CreatedAt kayıt anına çekilir, FirstCreatedAt değişmez (kullanıcıya gösterilmez).
    /// Silmede hesaba bağlı her şey temizlendiği için hesap yepyeni bir hesap gibi açılır: varsayılan "User" rolü, favorisiz, varsayılan bildirim tercihleri.
    /// </remarks>
    /// <param name="user">Silinmiş hesap (UserRoles yüklü)</param>
    /// <param name="pending">Doğrulanmış bekleyen kayıt</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Tamamlandığında biten görev</returns>
    private async Task ReactivateAsync(User user, PendingRegistration pending, CancellationToken cancellationToken)
    {
        var now = clock.GetLocalNow().DateTime;
        user.UserName = pending.UserName;
        user.DisplayName = pending.DisplayName;
        user.PasswordHash = pending.PasswordHash;
        user.EmailConfirmed = true;
        user.IsDeleted = false;
        user.DeletedAt = null;
        user.CreatedAt = now;
        user.UpdatedAt = now;
        user.LastLoginAt = now;
        user.FailedLoginCount = 0;
        user.LockoutEndAt = null;
        ResetTwoFactor(user);
        if (user.UserRoles.Count == 0)
            await AddDefaultRoleAsync(user, cancellationToken);
    }

    private static void ResetTwoFactor(User user)
    {
        user.TwoFactorEnabled = false;
        user.TwoFactorSecret = null;
        user.TwoFactorRecoveryCodes = null;
        user.TwoFactorLastUsedStep = null;
    }

    /// <summary>
    /// Kullanıcının kendi şifresini değiştirir ("Hesabım" › Şifreyi değiştir).
    /// </summary>
    /// <remarks>
    /// - Şifresi olan hesapta mevcut şifre doğrulanır; hatalı deneme giriş kilidi sayacına eklenir (şifre denemeye karşı).
    /// - Şifresi olmayan hesap (yalnızca Google ile giriş) mevcut şifre olmadan şifre belirler; sonra kullanıcı adıyla da girebilir.
    /// - Diğer tüm oturumlar kapanır ve bekleyen şifre sıfırlama bağlantıları geçersiz olur; bu oturum için yeni token döner.
    /// </remarks>
    /// <param name="userId">İsteği yapan kullanıcı</param>
    /// <param name="currentPassword">Mevcut şifre (şifresi olmayan hesapta yok sayılır)</param>
    /// <param name="newPassword">Yeni şifre</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Yeni token çifti ya da kullanıcıya gösterilecek hata metni</returns>
    public async Task<(TokenResponse? Token, string? Error)> ChangePasswordAsync(int userId, string? currentPassword, string newPassword, CancellationToken cancellationToken)
    {
        var user = await db.Users.FirstOrDefaultAsync(x => x.Id == userId && x.IsActive && !x.IsDeleted, cancellationToken);
        if (user is null)
            return (null, Lang.T("Hesap bulunamadı.", "Account not found.", "Konto nicht gefunden."));

        if (await db.UserRoles.AnyAsync(x => x.UserId == userId && x.Role.Name == RoleNames.Guest, cancellationToken))
            return (null, Lang.T("Misafir hesabının şifresi değiştirilemez.", "The guest account's password cannot be changed."));

        if (LockedUntil(user) is { } lockedUntil)
        {
            var at = lockedUntil.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

            return (null, Lang.T($"Çok fazla hatalı deneme yapıldı. {at}'e kadar tekrar deneyemezsin.", $"Too many failed attempts. Try again after {at}.",
                $"Zu viele Fehlversuche. Versuche es nach {at} erneut."));
        }

        if (user.PasswordHash is not null
            && hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword ?? string.Empty) == PasswordVerificationResult.Failed)
        {
            await RegisterFailureAsync(user, cancellationToken);

            return (null, Lang.T("Mevcut şifre hatalı.", "The current password is incorrect.", "Das aktuelle Passwort ist falsch."));
        }

        var now = clock.GetLocalNow().DateTime;
        user.PasswordHash = hasher.HashPassword(user, newPassword);
        user.UpdatedAt = now;
        ResetFailures(user);
        foreach (var reset in await db.PasswordResetTokens.Where(x => x.UserId == userId && x.UsedAt == null).ToListAsync(cancellationToken))
            reset.UsedAt = now;

        await db.SaveChangesAsync(cancellationToken);
        await RevokeAllAsync(userId, cancellationToken);
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("Password changed by its owner. UserId: {UserId}", userId);

        return (await IssueTokensAsync(user, cancellationToken), null);
    }

    private static string UserNameTaken => Lang.T("Bu kullanıcı adı kullanılıyor.", "This user name is already taken.", "Dieser Benutzername ist bereits vergeben.");

    /*
     * Ad / e-posta dolu mu. Silinmiş hesabın e-postası boşta sayılır (yeniden kayıt o hesabı geri açar); kullanıcı adı ise yalnızca aynı e-postalı silinmiş hesabın kendisine açıktır, başkası alamaz.
     */
    private async Task<string?> TakenErrorAsync(string userName, string email, CancellationToken cancellationToken) =>
        await db.Users.AnyAsync(x => x.UserName == userName && !(x.IsDeleted && x.Email == email), cancellationToken) ? UserNameTaken
        : await db.Users.AnyAsync(x => x.Email == email && !x.IsDeleted, cancellationToken)
            ? Lang.T("Bu e-posta adresiyle zaten bir hesap var. Giriş yapın veya şifrenizi sıfırlayın.", "An account with this e-mail already exists. Sign in or reset your password.",
                "Mit dieser E-Mail-Adresse gibt es bereits ein Konto. Melde dich an oder setze dein Passwort zurück.")
            : null;

    // PostgreSQL unique_violation (23505); Users tablosunda UserName ve Email unique index'li.
    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };

    /*
     * Google hesabı daha önce bağlandıysa o kullanıcıyla girer. Bağlı değilse, Google'ın DOĞRULADIĞI e-posta ile eşleşen mevcut hesaba bağlanır; o da yoksa yeni kullanıcı açılır. Doğrulanmamış e-postayla eşleştirme yapılmaz: aksi halde başkasının e-postasını yazan biri o kişinin hesabına girebilirdi.
     */
    public async Task<LoginOutcome> GoogleLoginAsync(GoogleUser google, CancellationToken cancellationToken)
    {
        var login = await db.UserLogins.Include(x => x.User)
            .FirstOrDefaultAsync(x => x.Provider == GoogleProvider && x.ProviderKey == google.Subject, cancellationToken);

        User user;
        var created = false;
        if (login is not null)
        {
            user = login.User;
            login.UpdatedAt = clock.GetLocalNow().DateTime;
        }
        else
        {
            if (!google.EmailVerified)
                return LoginOutcome.Failed;

            var email = google.Email.Trim().ToLowerInvariant();
            var existing = await db.Users.FirstOrDefaultAsync(x => x.Email == email, cancellationToken);
            if (existing is { EmailConfirmed: false })
                await DetachUnverifiedCredentialsAsync(existing, cancellationToken);

            created = existing is null;
            user = existing ?? await CreateGoogleUserAsync(google, email, cancellationToken);
            user.EmailConfirmed = true;
            user.Logins.Add(new UserLogin
            {
                Provider = GoogleProvider,
                ProviderKey = google.Subject,
                ProviderDisplayName = google.Name,
                UpdatedAt = clock.GetLocalNow().DateTime
            });
        }

        if (!user.IsActive)
            return LoginOutcome.Failed;

        // Silinmiş hesap Google ile de açılmaz; yeni Google bağlantısı da kaydedilmez (SaveChanges'tan önce dönülür).
        if (user.IsDeleted)
            return LoginOutcome.DeletedAccount(user);

        await db.SaveChangesAsync(cancellationToken); // Yeni kullanıcıysa Id oluşsun.
        if (created && user.IsActive)
            SendWelcomeEmail(user, viaGoogle: true);

        // Google girişi şifre kilidine takılmaz (şifre denemesi değil), ama 2FA açıksa kod yine istenir.
        return await FirstFactorPassedAsync(user, cancellationToken);
    }

    /*
     * Her durumda aynı şekilde döner (e-posta kayıtlı olsun olmasın): yanıttan hangi e-postaların kayıtlı olduğu anlaşılmasın.
     * E-posta arka planda gönderilir; SMTP süresi yanıt süresine yansıyıp aynı bilgiyi sızdırmasın.
     */
    public async Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(x => x.Email == normalized && x.IsActive && !x.IsDeleted, cancellationToken);
        if (user is null)
            return;

        var o = authOptions.Value;
        var rawToken = await CreatePasswordResetTokenAsync(user.Id, cancellationToken);

        // E-posta, isteği yapan sayfanın dilinde (Accept-Language) yazılır; bağlantıdaki lang da sıfırlama ekranını aynı dilde açar.
        var link = $"{o.PasswordResetUrl.TrimEnd('/')}/?resetToken={Uri.EscapeDataString(rawToken)}&lang={Lang.Code}";
        var name = WebUtility.HtmlEncode(user.DisplayName ?? user.UserName);
        var href = WebUtility.HtmlEncode(link);
        var subject = Lang.T("Maç Analiz şifre sıfırlama", "Match Forecast password reset", "Spielanalyse Passwort zurücksetzen");
        var body = Lang.T(
            $"""
                <p>Merhaba {name},</p>
                <p>Maç Analiz şifreni sıfırlamak için aşağıdaki bağlantıya tıkla. Bağlantı {o.PasswordResetTokenMinutes} dakika geçerli ve tek kullanımlıktır.</p>
                <p><a href="{href}">Şifremi sıfırla</a></p>
                <p>Bu isteği sen yapmadıysan bu e-postayı yok sayabilirsin; şifren değişmez.</p>
                """,
            $"""
                <p>Hello {name},</p>
                <p>Click the link below to reset your Match Forecast password. The link is valid for {o.PasswordResetTokenMinutes} minutes and can be used once.</p>
                <p><a href="{href}">Reset my password</a></p>
                <p>If you did not request this, you can ignore this e-mail; your password will not change.</p>
                """,
            $"""
                <p>Hallo {name},</p>
                <p>klicke auf den folgenden Link, um dein Spielanalyse-Passwort zurückzusetzen. Der Link ist {o.PasswordResetTokenMinutes} Minuten gültig und nur einmal verwendbar.</p>
                <p><a href="{href}">Passwort zurücksetzen</a></p>
                <p>Wenn du das nicht angefordert hast, kannst du diese E-Mail ignorieren; dein Passwort bleibt unverändert.</p>
                """);

        // IEmailSender singleton; istek bittikten sonra DbContext'e dokunmadan çalışır.
        _ = Task.Run(async () =>
        {
            try
            {
                await emailSender.SendAsync([user.Email], subject, body, isHtml: true, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Şifre sıfırlama e-postası gönderilemedi. UserId: {UserId}", user.Id);
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Tek kullanımlık şifre sıfırlama token'ı üretir ve hash'ini kaydeder (Auth:PasswordResetTokenMinutes geçerli).
    /// E-postadaki bağlantı ve SMS ile kurtarma (PhoneVerificationService) aynı token'ı kullanır; ikisi de POST /api/auth/reset-password'e gider.
    /// </summary>
    /// <param name="userId">Şifresi sıfırlanacak kullanıcı</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Token'ın düz hali (yalnızca bir kez görülür)</returns>
    public async Task<string> CreatePasswordResetTokenAsync(int userId, CancellationToken cancellationToken)
    {
        var rawToken = NewToken();
        db.PasswordResetTokens.Add(new PasswordResetToken
        {
            UserId = userId,
            TokenHash = Hash(rawToken),
            ExpiresAt = clock.GetLocalNow().DateTime.AddMinutes(authOptions.Value.PasswordResetTokenMinutes)
        });
        await db.SaveChangesAsync(cancellationToken);

        return rawToken;
    }

    // Başarılıysa yeni şifre kaydedilir, bekleyen tüm sıfırlama bağlantıları ve açık oturumlar geçersiz olur.
    public async Task<bool> ResetPasswordAsync(string token, string newPassword, CancellationToken cancellationToken)
    {
        var hash = Hash(token);
        var reset = await db.PasswordResetTokens.Include(x => x.User).FirstOrDefaultAsync(x => x.TokenHash == hash, cancellationToken);
        if (reset is null || reset.UsedAt is not null || reset.ExpiresAt <= clock.GetLocalNow().DateTime || !reset.User.IsActive || reset.User.IsDeleted)
            return false;

        reset.User.PasswordHash = hasher.HashPassword(reset.User, newPassword);
        reset.User.UpdatedAt = clock.GetLocalNow().DateTime;

        var pending = await db.PasswordResetTokens.Where(x => x.UserId == reset.UserId && x.UsedAt == null).ToListAsync(cancellationToken);
        foreach (var item in pending)
            item.UsedAt = clock.GetLocalNow().DateTime;

        await db.SaveChangesAsync(cancellationToken);
        await RevokeAllAsync(reset.UserId, cancellationToken);

        return true;
    }

    /*
     * Kayıtta e-posta doğrulanmadığı için başkası, kurbanın e-postasıyla şifresini kendi belirlediği bir hesap açabilir.
     * Kurban sonra Google ile girince hesap ona bağlanır ama saldırgan şifreyle girmeye devam ederdi (pre-account hijacking).
     * Google e-postanın sahibini doğruladığı için bu noktada doğrulanmamış şifre ve eski oturumlar geçersiz sayılır.
     * Refresh token'lar iptal edilmez, SİLİNİR: iptal edilmiş bir token tekrar gelince reuse detection kullanıcının tüm oturumlarını kapatır; saldırgan elindeki eski token'la gerçek sahibin yeni oturumunu tekrar tekrar düşürebilirdi.
     * Silinen token ise bilinmeyen token gibi yalnızca 401 alır. Hesabın sahibi şifreyle de girmek isterse "Şifremi unuttum" ile yeni şifre belirler. Değişiklikler çağıranın SaveChanges'ında (giriş kaydıyla aynı transaction'da) yazılır; kullanıcı pasifse hiçbiri kaydedilmez.
     */
    private async Task DetachUnverifiedCredentialsAsync(User user, CancellationToken cancellationToken)
    {
        logger.LogWarning("Doğrulanmamış e-postalı hesap Google girişine bağlanıyor; şifre ve eski oturumlar silindi. UserId: {UserId}", user.Id);

        user.PasswordHash = null;
        db.RefreshTokens.RemoveRange(await db.RefreshTokens.Where(x => x.UserId == user.Id).ToListAsync(cancellationToken));
    }

    // Kullanıcı adı e-postanın @ öncesinden türetilir; doluysa sonuna rastgele sayı eklenir.
    private async Task<User> CreateGoogleUserAsync(GoogleUser google, string email, CancellationToken cancellationToken)
    {
        var baseName = InvalidUserNameChars().Replace(email.Split('@')[0], "");
        if (baseName.Length < 3)
            baseName = "user";

        baseName = baseName[..Math.Min(baseName.Length, 40)];

        var userName = baseName;
        while (await db.Users.AnyAsync(x => x.UserName == userName, cancellationToken))
            userName = $"{baseName}{RandomNumberGenerator.GetInt32(1000, 10000)}";

        var user = new User { UserName = userName, Email = email, DisplayName = google.Name };
        await AddDefaultRoleAsync(user, cancellationToken);
        db.Users.Add(user);

        return user;
    }

    private async Task AddDefaultRoleAsync(User user, CancellationToken cancellationToken)
    {
        var roleId = await db.Roles.Where(x => x.Name == RoleNames.User).Select(x => x.Id).FirstOrDefaultAsync(cancellationToken);
        if (roleId != 0)
            user.UserRoles.Add(new UserRole { RoleId = roleId });
    }

    [GeneratedRegex("[^a-z0-9._-]")]
    private static partial Regex InvalidUserNameChars();

    private async Task<TokenResponse> IssueTokensAsync(User user, CancellationToken cancellationToken, RefreshToken? replaced = null)
    {
        // Etkin roller: kullanıcıya doğrudan verilenler + üyesi olduğu grupların rolleri.
        var roles = await db.Roles
            .Where(r => r.UserRoles.Any(ur => ur.UserId == user.Id)
                        || r.GroupRoles.Any(gr => gr.Group.UserGroups.Any(ug => ug.UserId == user.Id)))
            .Select(r => r.Name)
            .ToListAsync(cancellationToken);

        // Etkin yetkiler (Admin => tümü). Token'a yazılır; rol/yetki değişikliği bir sonraki token yenilemesinde yansır.
        var permissions = (await permissionResolver.ForUsersAsync([user.Id], cancellationToken))[user.Id];

        // Admin için 2FA zorunlu (geçiş süresi yok): 2FA'sı kapalı Admin'in token'ına Admin rolü ve hiçbir yetki yazılmaz.
        // /api/me twoFactorRequired döner; kullanıcı 2FA'yı açınca token yenilemesiyle yetkileri gelir.
        if (!user.TwoFactorEnabled && roles.Remove(RoleNames.Admin))
            permissions = [];

        var access = jwt.CreateAccessToken(user.Id, user.UserName, roles, permissions);

        var rawRefreshToken = NewToken();
        var refresh = new RefreshToken
        {
            UserId = user.Id,
            TokenHash = Hash(rawRefreshToken),
            ExpiresAt = clock.GetLocalNow().DateTime.AddDays(options.Value.RefreshTokenExpiryDays)
        };
        db.RefreshTokens.Add(refresh);

        if (replaced is not null)
            replaced.ReplacedByTokenHash = refresh.TokenHash;

        // Kullanıcı güncellemesi (LastLoginAt), eski token'ın iptali ve yeni token tek SaveChanges'ta (tek transaction).
        await db.SaveChangesAsync(cancellationToken);

        return new TokenResponse(access.Token, "Bearer", access.ExpiresAt, rawRefreshToken, new DateTimeOffset(refresh.ExpiresAt));
    }

    // 64 byte kriptografik rastgele değer, URL'de güvenle taşınabilir (base64url).
    private static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(64));

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
/// <summary>
/// Giriş sonucu: Token (giriş tamam), Challenge (2FA kodu gerekli), LockedUntil (hesap kilitli) veya hiçbiri (başarısız; sebebi dışarı sızdırılmaz).
/// Deleted: bilgiler doğru ama hesap silinmiş; kayıt ekranına yönlendirilir.
/// </summary>
public sealed record LoginOutcome(TokenResponse? Token = null, TwoFactorChallengeResponse? Challenge = null, DateTime? LockedUntil = null,
    DeletedAccountInfo? Deleted = null)
{
    public static readonly LoginOutcome Failed = new();

    /// <summary>
    /// Silinmiş hesaba doğru bilgilerle giriş denemesi: kayıt ekranı bu ad ve e-postayla doldurulur.
    /// </summary>
    /// <param name="user">Silinmiş hesap</param>
    /// <returns>Giriş sonucu</returns>
    public static LoginOutcome DeletedAccount(User user) => new(Deleted: new DeletedAccountInfo(user.UserName, user.Email));
}

/// <summary>
/// Silinmiş hesabın kayıt formuna taşınacak bilgileri.
/// </summary>
public sealed record DeletedAccountInfo(string UserName, string Email);