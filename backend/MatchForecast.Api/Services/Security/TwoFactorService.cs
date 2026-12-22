using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MatchForecast.Api.Options;
using MatchForecast.Data.Entity;
using MatchForecast.Data.Security;
using MatchForecast.Models.Response;
using Microsoft.Extensions.Options;
using QRCoder;

namespace MatchForecast.Api.Services.Security;

/*
 * İki adımlı doğrulama (TOTP).
 * - Kurulum: Setup yeni bir secret üretir (şifreli saklanır, Enabled=false); kullanıcı QR'ı authenticator uygulamasıyla okutur ve uygulamadaki kodla Enable'ı çağırır. Kod doğruysa açılır ve 8 kurtarma kodu bir kez gösterilir.
 * - Giriş: şifre doğruysa ve 2FA açıksa token yerine kısa ömürlü bir "challenge" token verilir (CreateChallenge). Bu token imzalıdır (HMAC-SHA256, anahtar Jwt:SecretKey'den türetilir) ve yalnızca kullanıcı id'si ile bitiş zamanını taşır; kendisi giriş yetkisi vermez, yalnızca kodla birlikte POST /api/auth/2fa'da işe yarar.
 * - Kod: 6 haneli TOTP (aynı kod ikinci kez kabul edilmez) veya tek kullanımlık kurtarma kodu.
 * - Secret'ı şifrelemek/çözmek için IAppSettingsCrypto yalnızca gerektiğinde alınır (testlerde ve ayarlar DB'den yüklenmediğinde giriş akışının geri kalanı çalışmaya devam etsin).
 */
public sealed class TwoFactorService(IServiceProvider services, IOptions<JwtOptions> jwtOptions, IOptions<AuthOptions> authOptions)
{
    public const int RecoveryCodeCount = 8;
    private const string RecoveryAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // Karışan karakterler (0/O, 1/I/L) yok

    private IAppSettingsCrypto Crypto => services.GetRequiredService<IAppSettingsCrypto>();

    // ---------- Giriş ikinci adımı ----------

    public TwoFactorChallengeResponse CreateChallenge(User user, DateTimeOffset now)
    {
        var lifetime = TimeSpan.FromMinutes(Math.Max(1, authOptions.Value.TwoFactorChallengeMinutes));
        var expires = now + lifetime;
        var payload = $"{user.Id.ToString(CultureInfo.InvariantCulture)}:{expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        var token = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload)) + "." + Base64Url.EncodeToString(Sign(payload));

        return new TwoFactorChallengeResponse(true, token, expires, (int)lifetime.TotalSeconds);
    }

    // İmza ve süre geçerliyse kullanıcı id'si, değilse null.
    public int? ReadChallenge(string? token, DateTimeOffset now)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 2 })
            return null;

        try
        {
            var payload = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0]));
            var signature = Base64Url.DecodeFromChars(parts[1]);
            if (!CryptographicOperations.FixedTimeEquals(signature, Sign(payload)))
                return null;

            var fields = payload.Split(':');
            if (fields.Length != 2
                || !int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
                || !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
                || now.ToUnixTimeSeconds() > expires)

                return null;

            return userId;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private byte[] Sign(string payload)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes("2fa-challenge:" + jwtOptions.Value.SecretKey));

        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload));
    }

    // ---------- Kod doğrulama ----------

    /*
     * 6 haneli TOTP veya kurtarma kodu. Doğruysa kullanıcı üzerinde gerekli değişiklik yapılır (son adım / kullanılan kurtarma kodu silinir); kaydetmek çağıranın işidir. requireEnabled=false: kurulum onayı (secret var, henüz kapalı).
     */
    public bool VerifyCode(User user, string? code, DateTimeOffset now, bool requireEnabled = true)
    {
        if (user.TwoFactorSecret is null || (requireEnabled && !user.TwoFactorEnabled))
            return false;

        var secret = Convert.FromBase64String(Crypto.Decrypt(user.TwoFactorSecret));
        var step = Totp.Verify(secret, code, now, user.TwoFactorLastUsedStep);
        if (step is not null)
        {
            user.TwoFactorLastUsedStep = step;

            return true;
        }

        return requireEnabled && TryUseRecoveryCode(user, code);
    }

    private static bool TryUseRecoveryCode(User user, string? code)
    {
        var normalized = NormalizeRecoveryCode(code);
        if (normalized.Length != 8 || string.IsNullOrEmpty(user.TwoFactorRecoveryCodes))
            return false;

        var hashes = user.TwoFactorRecoveryCodes.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        var hash = HashRecoveryCode(normalized);
        if (!hashes.Remove(hash))
            return false;

        user.TwoFactorRecoveryCodes = string.Join(';', hashes);

        return true;
    }

    // ---------- Kurulum / yönetim (GET/POST /api/me/2fa) ----------

    public static TwoFactorStatusResponse Status(User user) =>
        new(user.TwoFactorEnabled, user.TwoFactorEnabled ? CountRecoveryCodes(user) : 0);

    // Yeni secret (önceki onaylanmamış kurulumun yerine geçer). 2FA zaten açıksa çağıran engeller.
    public TwoFactorSetupResponse Setup(User user)
    {
        var secret = Totp.NewSecret();
        user.TwoFactorSecret = Crypto.Encrypt(Convert.ToBase64String(secret));
        user.TwoFactorEnabled = false;
        user.TwoFactorRecoveryCodes = null;
        user.TwoFactorLastUsedStep = null;

        var uri = Totp.OtpAuthUri(authOptions.Value.TwoFactorIssuer, user.UserName, secret);
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(6);

        var base32 = Totp.ToBase32(secret);
        var grouped = string.Join(' ', Enumerable.Range(0, (base32.Length + 3) / 4).Select(i => base32.Substring(i * 4, Math.Min(4, base32.Length - i * 4))));

        return new TwoFactorSetupResponse(grouped, uri, "data:image/png;base64," + Convert.ToBase64String(png));
    }

    // Kurulumu onaylar: kod doğruysa açar ve kurtarma kodlarını döner; değilse null.
    public IReadOnlyList<string>? Enable(User user, string? code, DateTimeOffset now)
    {
        if (user.TwoFactorEnabled || !VerifyCode(user, code, now, requireEnabled: false))
            return null;

        user.TwoFactorEnabled = true;

        return NewRecoveryCodes(user);
    }

    public static void Disable(User user)
    {
        user.TwoFactorEnabled = false;
        user.TwoFactorSecret = null;
        user.TwoFactorRecoveryCodes = null;
        user.TwoFactorLastUsedStep = null;
    }

    // Yeni kurtarma kodları üretir (eskiler geçersiz olur); düz halleri yalnızca bu dönüşte görülür.
    public static IReadOnlyList<string> NewRecoveryCodes(User user)
    {
        var codes = Enumerable.Range(0, RecoveryCodeCount).Select(_ => NewRecoveryCode()).ToList();
        user.TwoFactorRecoveryCodes = string.Join(';', codes.Select(c => HashRecoveryCode(NormalizeRecoveryCode(c))));

        return codes;
    }

    private static int CountRecoveryCodes(User user) =>
        user.TwoFactorRecoveryCodes?.Split(';', StringSplitOptions.RemoveEmptyEntries).Length ?? 0;

    private static string NewRecoveryCode()
    {
        var chars = Enumerable.Range(0, 8).Select(_ => RecoveryAlphabet[RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length)]).ToArray();

        return new string(chars, 0, 4) + "-" + new string(chars, 4, 4);
    }

    private static string NormalizeRecoveryCode(string? code) =>
        new string((code ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static string HashRecoveryCode(string normalized) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
}