using System.Security.Cryptography;
using System.Text;

namespace MatchForecast.Api.Services.Security;

/*
 * TOTP (RFC 6238): HMAC-SHA1, 30 saniyelik adım, 6 haneli kod. Google Authenticator, Microsoft Authenticator, 1Password vb. ile uyumludur. Sunucu ve telefon saatindeki küçük fark için bir önceki ve bir sonraki adım da kabul edilir (±30 sn).
 * Secret 20 byte rastgele değerdir; kullanıcıya Base32 (RFC 4648, dolgusuz) olarak gösterilir.
 */
public static class Totp
{
    public const int Digits = 6;
    public const int StepSeconds = 30;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    public static long StepAt(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(step & 0xFF);
            step >>= 8;
        }

        var hash = HMACSHA1.HashData(secret, counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];

        return (binary % 1_000_000).ToString("D6");
    }

    // Kod geçerliyse eşleşen adım, değilse null. lastUsedStep ve öncesi kabul edilmez (aynı kodun tekrar kullanımı).
    public static long? Verify(byte[] secret, string? code, DateTimeOffset now, long? lastUsedStep, int window = 1)
    {
        var normalized = new string((code ?? "").Where(char.IsDigit).ToArray());
        if (normalized.Length != Digits)
            return null;

        var current = StepAt(now);
        for (var step = current - window; step <= current + window; step++)
        {
            if (lastUsedStep is { } used && step <= used)
                continue;

            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(normalized)))
                return step;
        }

        return null;
    }

    public static string ToBase32(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            sb.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);

        return sb.ToString();
    }

    // otpauth://totp/Issuer:account?secret=...&issuer=... (QR kodun içeriği; uygulama bunu tarar).
    public static string OtpAuthUri(string issuer, string account, byte[] secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(account)}" +
        $"?secret={ToBase32(secret)}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
}