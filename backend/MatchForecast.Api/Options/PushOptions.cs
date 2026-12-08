namespace MatchForecast.Api.Options;

/*
 * Web Push bildirimleri (Push bölümü). VAPID anahtar çifti bir kez üretilir ve değişmez: değişirse var olan tüm abonelikler
 * geçersiz olur, kullanıcıların bildirimi yeniden açması gerekir. Üretmek için: npx web-push generate-vapid-keys
 * - PublicKey / PrivateKey: VAPID anahtarları (base64url). Biri boşsa push kapalıdır: favori yıldızı çalışır, bildirim
 *   gitmez ve arayüzde bildirim düğmesi görünmez. PrivateKey gizlidir (app_settings'e şifreli yazılır, repoya girmez).
 * - Subject: push servisinin sorun olursa ulaşacağı adres ("mailto:..." veya "https://...").
 * - LineupLeadMinutes: başlamaya bu kadar dakika kala resmi 11'lere bakılmaya başlanır (açıklanınca bildirim gider).
 * - KickoffGraceMinutes: maç başladıktan sonra "maç başladı" bildirimi bu süre içinde gönderilir; tarama gecikirse
 *   (uygulama kapalıydı) eski bildirim gönderilmez.
 * - TtlMinutes: cihaz kapalıysa push servisinin bildirimi bekletme süresi; süre geçince bildirim düşer.
 */
public sealed class PushOptions
{
    public const string Section = "Push";

    public string PublicKey { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
    public string Subject { get; set; } = "mailto:info@matchforecast.online";
    public int LineupLeadMinutes { get; set; } = 60;
    public int KickoffGraceMinutes { get; set; } = 20;
    public int TtlMinutes { get; set; } = 30;

    public bool Enabled => !string.IsNullOrWhiteSpace(PublicKey) && !string.IsNullOrWhiteSpace(PrivateKey);
}