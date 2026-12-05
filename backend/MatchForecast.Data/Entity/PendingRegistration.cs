namespace MatchForecast.Data.Entity;

/*
 * E-posta doğrulaması bekleyen kayıt (AuthService.StartRegistrationAsync → CompleteRegistrationAsync). Veritabanında
 * tutulur: Redis'e ulaşılamasa da kayıt tamamlanabilir ve API'nin hangi örneğine gelindiği önemli değildir.
 * - Email (anahtar, küçük harf): aynı e-postayla yeniden başlatmak satırı yeni kodla günceller, eski kod geçersiz olur.
 * - Şifre ve kod yalnızca hash olarak tutulur.
 * - Süresi dolan satırlar günlük temizlikte silinir (TokenCleanUpWorker); doğrulanan ya da deneme hakkı biten satır hemen silinir.
 */
public sealed class PendingRegistration
{
    public string Email { get; set; } = "";
    public string UserName { get; set; } = "";
    public string? DisplayName { get; set; }
    public string PasswordHash { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
}