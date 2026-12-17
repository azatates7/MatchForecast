using MatchForecast.Common.Enums;

namespace MatchForecast.Data.Entity;

/*
 * Bekleyen SMS doğrulaması (PhoneVerificationService). Kullanıcı ve amaç başına tek satır: yeniden kod istemek satırı yeni kodla günceller, eski kod geçersiz olur.
 * - PhoneHash: kodun gönderildiği numaranın HMAC'i (users.telephone ile aynı biçim); numaranın kendisi tutulmaz.
 * - PhoneHint: maskeli numara ("+90 5** *** ** 67"); ekranda "kod şu numaraya gönderildi" demek için.
 * - Kod yalnızca SHA-256 hash olarak tutulur.
 * - Doğrulanan ya da deneme hakkı biten satır hemen silinir; süresi dolanlar günlük temizlikte silinir (TokenCleanUpWorker).
 */
public sealed class PhoneVerification
{
    public int UserId { get; set; }
    public User User { get; set; } = null!;
    public PhoneVerificationPurpose Purpose { get; set; }
    public string PhoneHash { get; set; } = "";
    public string PhoneHint { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
}