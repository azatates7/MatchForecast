namespace MatchForecast.Data.Entity;

/*
 * Tarayıcının Web Push aboneliği (PushManager.subscribe çıktısı). Kullanıcının her tarayıcısı / cihazı ayrı satırdır.
 * - Endpoint tekildir: aynı tarayıcıda başka hesapla giriş yapılırsa abonelik yeni kullanıcıya geçer.
 * - P256dh / Auth: bildirim içeriğini şifrelemek için tarayıcının açık anahtarı ve doğrulama sırrı.
 * - Language: bildirim metninin dili ("tr" | "en" | "de"), abone olunduğu andaki arayüz dili.
 * - Push servisi 404 / 410 dönerse (kullanıcı izni kaldırdı, abonelik süresi doldu) satır silinir.
 */
public sealed class UserPushSubscription
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    public string Language { get; set; } = "tr";
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSentAt { get; set; }

    public User User { get; set; } = null!;
}