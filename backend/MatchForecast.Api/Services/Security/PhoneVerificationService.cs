using System.Security.Cryptography;
using System.Text;
using MatchForecast.Api.Options;
using MatchForecast.Common.Enums;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using MatchForecast.Infrastructure.Sms;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Security;

/// <summary>
/// Yöneticinin kurtarma telefonu: SMS koduyla ekleme / değiştirme ve SMS ile şifre kurtarma.
/// </summary>
/// <remarks>
/// - Numara düz metin tutulmaz: users.telephone, E.164 numaranın HMAC-SHA256'sıdır (anahtar Jwt:SecretKey'den türetilir). Düz SHA-256 olsaydı 10 haneli numara uzayı DB sızdığında kolayca taranırdı. Jwt:SecretKey değişirse kayıtlı numaralar eşleşmez; yöneticiler numarayı yeniden doğrular.
/// - Geri çevrilemediği için ekranda yalnızca maskeli hali (TelephoneHint) görünür; SMS ile kurtarmada numara yeniden yazılır, hash'i kayıtlıyla eşleşirse kod o numaraya gider.
/// - Ekleme / değiştirme: kod yeni numaraya gider; doğrulanınca alanlar güncellenir. API'den silme yoktur.
/// - Kurtarma: e-posta + numara; kod doğruysa tek kullanımlık şifre sıfırlama token'ı verilir (e-postadaki bağlantıyla aynı akış). Şifre sıfırlansa da yöneticinin girişi 2FA kodunu ister.
/// - Kurtarma yanıtı her durumda aynıdır (hesap yok / yönetici değil / numara tutmuyor / bekleme süresi): hangi e-postanın yönetici olduğu ya da kayıtlı numara anlaşılmasın. SMS arka planda gönderilir, yanıt süresi de aynı bilgiyi sızdırmasın.
/// - Kod 6 hane, Auth:PhoneCodeMinutes geçerli, en fazla MaxAttempts deneme; aynı amaçla yeni kod Auth:PhoneCodeResendSeconds sonra istenebilir. Kod yalnızca hash olarak tutulur.
/// - Netgsm yalnızca Türkiye numaralarına gönderdiği için yalnızca +90 5XX cep numaraları kabul edilir.
/// </remarks>
public sealed class PhoneVerificationService(
    AppDbContext db,
    AuthService auth,
    ISmsSender sms,
    IOptions<JwtOptions> jwtOptions,
    IOptions<AuthOptions> authOptions,
    ILogger<PhoneVerificationService> logger,
    TimeProvider clock)
{
    public const int CodeLength = 6;
    public const int MaxAttempts = 5;

    // ---------- Numara biçimi ----------

    /// <summary>
    /// Numarayı E.164 biçimine çevirir; yönetici Türkiye dışında da olabilir.
    /// Ülke kodlu yazım ("+44 7700 900123", "0044…") her ülke için kabul edilir: ülke kodu dahil 8–15 hane, ilk hane 0 olamaz.
    /// Ülke kodsuz yazım Türkiye numarası sayılır ("0532 123 45 67", "5321234567" =&gt; "+905321234567").
    /// Türkiye (+90) numarasında yalnızca cep (5XX) kabul edilir; ülke kodundan sonra yazılan yurt içi 0 atılır ("+90 0532…").
    /// Geçersizse null.
    /// </summary>
    /// <param name="input">Kullanıcının yazdığı numara</param>
    /// <returns>E.164 numara ya da null</returns>
    public static string? Normalize(string? input)
    {
        var text = (input ?? "").Trim();
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        var international = text.StartsWith('+') || digits.StartsWith("00", StringComparison.Ordinal);
        if (digits.StartsWith("00", StringComparison.Ordinal))
            digits = digits[2..];

        if (!international)
        {
            if (digits.Length == 11 && digits[0] == '0')
                digits = "9" + digits;
            else if (digits.Length == 10)
                digits = "90" + digits;
            else
                return null;
        }

        if (digits.StartsWith("900", StringComparison.Ordinal))
            digits = "90" + digits[3..];

        if (digits.StartsWith("90", StringComparison.Ordinal))
            return digits.Length == 12 && digits[2] == '5' ? "+" + digits : null;

        return digits.Length is >= 8 and <= 15 && digits[0] != '0' ? "+" + digits : null;
    }

    /// <summary>
    /// Maskeli gösterim: "+905321234567" =&gt; "+90 5** *** ** 67"; diğer ülkelerde ilk 3 ve son 2 hane görünür ("+447700900123" =&gt; "+447 ******* 23").
    /// </summary>
    /// <param name="e164">E.164 numara (Normalize sonucu)</param>
    /// <returns>Maskeli numara</returns>
    public static string Hint(string e164) =>
        e164.StartsWith("+90", StringComparison.Ordinal)
            ? $"+90 {e164[3]}** *** ** {e164[^2..]}"
            : $"{e164[..4]} {new string('*', e164.Length - 6)} {e164[^2..]}";

    /// <summary>
    /// users.telephone ve phone_verifications.phone_hash biçimi: HMAC-SHA256 (hex, küçük harf).
    /// </summary>
    /// <param name="e164">E.164 numara (Normalize sonucu)</param>
    /// <returns>64 karakterlik hash</returns>
    public string Hash(string e164)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes("phone:" + jwtOptions.Value.SecretKey));

        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(e164)));
    }

    // ---------- Yönetici: kendi telefonu (GET/POST /api/me/phone) ----------

    /// <summary>
    /// Kayıtlı numaranın maskeli hali ve bekleyen (doğrulanmamış) değişiklik.
    /// </summary>
    /// <param name="user">İsteği yapan yönetici</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Telefon durumu</returns>
    public async Task<PhoneStatusResponse> StatusAsync(User user, CancellationToken cancellationToken)
    {
        var now = clock.GetLocalNow().DateTime;
        var pending = await db.PhoneVerifications.AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == user.Id && x.Purpose == PhoneVerificationPurpose.Change && x.ExpiresAt > now, cancellationToken);

        return new PhoneStatusResponse(user.TelephoneVerified ? user.TelephoneHint : null, user.TelephoneVerified, pending?.PhoneHint,
            pending is null ? null : ToOffset(pending.ExpiresAt));
    }

    /// <summary>
    /// Ekleme / değiştirmenin 1. adımı: yeni numaraya kod gönderir.
    /// Kayıtlı numara henüz değişmez.
    /// </summary>
    /// <param name="user">İsteği yapan yönetici</param>
    /// <param name="phone">Yeni numara</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Gönderildiyse Sent; değilse Error ve HTTP durum kodu</returns>
    public async Task<(PhoneCodeSentResponse? Sent, string? Error, int Status)> StartChangeAsync(User user, string phone, CancellationToken cancellationToken)
    {
        if (Normalize(phone) is not { } e164)
            return (null, InvalidPhoneMessage, StatusCodes.Status400BadRequest);

        var hash = Hash(e164);
        if (user.TelephoneVerified && user.Telephone == hash)
            return (null, Lang.T("Bu numara zaten kayıtlı ve doğrulanmış.", "This number is already registered and verified.",
                "Diese Nummer ist bereits registriert und bestätigt."), StatusCodes.Status409Conflict);

        var (pending, wait) = await PrepareAsync(user.Id, PhoneVerificationPurpose.Change, cancellationToken);
        if (wait is { } seconds)
            return (null, WaitMessage(seconds), StatusCodes.Status429TooManyRequests);

        var code = NewCode();
        Fill(pending, hash, Hint(e164), code);
        await db.SaveChangesAsync(cancellationToken);

        // Beklenerek gönderilir: gönderilemezse yönetici hemen hata görür, kodsuz bekleyip süresini doldurmaz.
        try
        {
            await sms.SendAsync(e164, Message(code), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Phone verification SMS could not be sent. UserId: {UserId}", user.Id);
            db.PhoneVerifications.Remove(pending);
            await db.SaveChangesAsync(CancellationToken.None); // Gönderilmeyen kodun satırı kalmasın; istek iptal edilmiş olsa da silinir.

            return (null, Lang.T("SMS gönderilemedi; numarayı kontrol edip biraz sonra tekrar deneyin.",
                "The SMS could not be sent; check the number and try again later.",
                "Die SMS konnte nicht gesendet werden; prüfe die Nummer und versuche es später erneut."), StatusCodes.Status400BadRequest);
        }

        return (Sent(pending), null, StatusCodes.Status202Accepted);
    }

    /// <summary>
    /// Ekleme / değiştirmenin 2. adımı: kod doğruysa numara (hash'i ve maskeli hali) kullanıcıya yazılır.
    /// </summary>
    /// <param name="user">İsteği yapan yönetici</param>
    /// <param name="code">SMS ile gelen kod</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>null: doğrulandı; değilse kullanıcıya gösterilecek hata metni</returns>
    public async Task<string?> VerifyChangeAsync(User user, string code, CancellationToken cancellationToken)
    {
        var pending = await db.PhoneVerifications.FirstOrDefaultAsync(x => x.UserId == user.Id && x.Purpose == PhoneVerificationPurpose.Change, cancellationToken);
        if (await CheckCodeAsync(pending, code, cancellationToken) is { } error)
            return error;

        user.Telephone = pending!.PhoneHash; // CheckCodeAsync null döndüyse satır vardır
        user.TelephoneHint = pending.PhoneHint;
        user.TelephoneVerified = true;
        user.UpdatedAt = clock.GetLocalNow().DateTime;
        db.PhoneVerifications.Remove(pending);
        await db.SaveChangesAsync(cancellationToken);
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("Recovery phone verified. UserId: {UserId}", user.Id);

        return null;
    }

    // ---------- SMS ile şifre kurtarma (POST /api/auth/phone-recovery) ----------

    /// <summary>
    /// Kurtarmanın 1. adımı: e-posta aktif bir yöneticiye aitse ve numara kayıtlı doğrulanmış numarayla eşleşirse o numaraya kod gönderir.
    /// Yanıt her durumda aynıdır.
    /// </summary>
    /// <param name="email">Hesabın e-postası</param>
    /// <param name="phone">Hesaptaki numara</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Gönderilmiş gibi yanıt; numara geçersizse null</returns>
    public async Task<PhoneCodeSentResponse?> StartRecoveryAsync(string email, string phone, CancellationToken cancellationToken)
    {
        if (Normalize(phone) is not { } e164)
            return null;

        var hint = Hint(e164);
        var expiresAt = clock.GetUtcNow().AddMinutes(Math.Max(1, authOptions.Value.PhoneCodeMinutes));
        var hash = Hash(e164);
        var normalized = email.Trim().ToLowerInvariant();
        var user = await db.Users
            .Where(x => x.Email == normalized && x.IsActive && !x.IsDeleted && x.TelephoneVerified && x.Telephone == hash)
            .Where(AdminGuard.IsAdmin)
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null)
            return new PhoneCodeSentResponse(hint, expiresAt, CodeLength);

        var (pending, wait) = await PrepareAsync(user.Id, PhoneVerificationPurpose.Recovery, cancellationToken);
        if (wait is not null)
            return new PhoneCodeSentResponse(hint, expiresAt, CodeLength);

        var code = NewCode();
        Fill(pending, hash, hint, code);
        await db.SaveChangesAsync(cancellationToken);

        // ISmsSender, istek bittikten sonra DbContext'e dokunmadan çalışır; hata yalnızca loglanır.
        var message = Message(code);
        var userId = user.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                await sms.SendAsync(e164, message, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Password recovery SMS could not be sent. UserId: {UserId}", userId);
            }
        }, CancellationToken.None);

        return Sent(pending);
    }

    /// <summary>
    /// Kurtarmanın 2. adımı: kod doğruysa tek kullanımlık şifre sıfırlama token'ı döner.
    /// </summary>
    /// <param name="email">Hesabın e-postası</param>
    /// <param name="code">SMS ile gelen kod</param>
    /// <param name="cancellationToken">İptal belirteci</param>
    /// <returns>Token ya da kullanıcıya gösterilecek hata metni</returns>
    public async Task<(string? ResetToken, string? Error)> VerifyRecoveryAsync(string email, string code, CancellationToken cancellationToken)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var pending = await db.PhoneVerifications.Include(x => x.User)
            .FirstOrDefaultAsync(x => x.User.Email == normalized && x.Purpose == PhoneVerificationPurpose.Recovery, cancellationToken);
        if (await CheckCodeAsync(pending, code, cancellationToken) is { } error)
            return (null, error);

        var user = pending!.User; // CheckCodeAsync null döndüyse satır vardır
        db.PhoneVerifications.Remove(pending);
        await db.SaveChangesAsync(cancellationToken);

        // Kod gönderildikten sonra hesap kapatılmış ya da numara değişmiş olabilir.
        if (!user.IsActive || user.IsDeleted || !user.TelephoneVerified || user.Telephone != pending.PhoneHash)
            return (null, ExpiredMessage);

        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("Password recovery by SMS verified. UserId: {UserId}", user.Id);

        return (await auth.CreatePasswordResetTokenAsync(user.Id, cancellationToken), null);
    }

    // ---------- Ortak ----------

    // Kullanıcı ve amaç için satırı getirir ya da ekler. Son kod Auth:PhoneCodeResendSeconds içinde gönderildiyse kalan saniye döner (satır değiştirilmez).
    private async Task<(PhoneVerification Pending, int? WaitSeconds)> PrepareAsync(int userId, PhoneVerificationPurpose purpose, CancellationToken cancellationToken)
    {
        var now = clock.GetLocalNow().DateTime;
        var pending = await db.PhoneVerifications.FirstOrDefaultAsync(x => x.UserId == userId && x.Purpose == purpose, cancellationToken);
        if (pending is null)
        {
            db.PhoneVerifications.Add(pending = new PhoneVerification { UserId = userId, Purpose = purpose });

            return (pending, null);
        }

        var readyAt = pending.CreatedAt.AddSeconds(Math.Max(0, authOptions.Value.PhoneCodeResendSeconds));

        return readyAt > now && pending.ExpiresAt > now ? (pending, (int)Math.Ceiling((readyAt - now).TotalSeconds)) : (pending, null);
    }

    private void Fill(PhoneVerification pending, string phoneHash, string hint, string code)
    {
        var now = clock.GetLocalNow().DateTime;
        pending.PhoneHash = phoneHash;
        pending.PhoneHint = hint;
        pending.CodeHash = HashCode(code);
        pending.Attempts = 0;
        pending.CreatedAt = now;
        pending.ExpiresAt = now.AddMinutes(Math.Max(1, authOptions.Value.PhoneCodeMinutes));
    }

    // null: kod doğru (satır çağıranda silinir). Yanlışsa deneme sayılır; hak bitince satır silinir.
    private async Task<string?> CheckCodeAsync(PhoneVerification? pending, string code, CancellationToken cancellationToken)
    {
        if (pending is null || pending.ExpiresAt <= clock.GetLocalNow().DateTime)
            return ExpiredMessage;

        var digits = new string(code.Where(char.IsAsciiDigit).ToArray());
        if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(HashCode(digits)), Encoding.ASCII.GetBytes(pending.CodeHash)))
            return null;

        var attempts = pending.Attempts + 1;
        if (attempts >= MaxAttempts)
        {
            db.PhoneVerifications.Remove(pending);
            await db.SaveChangesAsync(cancellationToken);

            return Lang.T("Çok fazla hatalı deneme. Yeni kod isteyin.", "Too many wrong attempts. Request a new code.", "Zu viele Fehlversuche. Fordere einen neuen Code an.");
        }

        pending.Attempts = attempts;
        await db.SaveChangesAsync(cancellationToken);

        return Lang.T($"Kod hatalı. Kalan deneme: {MaxAttempts - attempts}.", $"Wrong code. Attempts left: {MaxAttempts - attempts}.",
            $"Falscher Code. Verbleibende Versuche: {MaxAttempts - attempts}.");
    }

    private static PhoneCodeSentResponse Sent(PhoneVerification pending) => new(pending.PhoneHint, ToOffset(pending.ExpiresAt), CodeLength);

    // Entity saatleri İstanbul saatidir (AppDbContext dönüştürücüsü).
    private static DateTimeOffset ToOffset(DateTime istanbul) =>
        new(DateTime.SpecifyKind(istanbul, DateTimeKind.Unspecified), IstanbulTime.Zone.GetUtcOffset(istanbul));

    private static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);

    private static string HashCode(string code) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    // SMS dili isteği yapan sayfanın dilidir (Accept-Language). Kod başta: telefonların otomatik kod okuması kolay yakalasın.
    private string Message(string code) => Lang.T(
        $"{code} Maç Analiz doğrulama kodun. {Math.Max(1, authOptions.Value.PhoneCodeMinutes)} dakika geçerli. Kimseyle paylaşma.",
        $"{code} is your Match Forecast verification code. It is valid for {Math.Max(1, authOptions.Value.PhoneCodeMinutes)} minutes. Do not share it.",
        $"{code} ist dein Spielanalyse-Code. Er gilt {Math.Max(1, authOptions.Value.PhoneCodeMinutes)} Minuten. Teile ihn mit niemandem.");

    public static string InvalidPhoneMessage =>
        Lang.T("Geçerli bir cep telefonu girin: ülke kodunu seçip numarayı yazın (ör. +90 532 123 45 67, +44 7700 900123).",
            "Enter a valid mobile number: choose the country code and type the number (e.g. +90 532 123 45 67, +44 7700 900123).",
            "Gib eine gültige Handynummer ein: Wähle die Landesvorwahl und tippe die Nummer (z. B. +49 1512 3456789).");

    private static string ExpiredMessage =>
        Lang.T("Kodun süresi doldu ya da kod istenmedi. Yeni kod isteyin.", "The code has expired or was not requested. Request a new code.",
            "Der Code ist abgelaufen oder wurde nicht angefordert. Fordere einen neuen Code an.");

    private static string WaitMessage(int seconds) =>
        Lang.T($"Yeni kod için {seconds} sn bekleyin.", $"Wait {seconds} s before requesting a new code.", $"Warte {seconds} Sek., bevor du einen neuen Code anforderst.");
}