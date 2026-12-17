namespace MatchForecast.Infrastructure.Options;

/*
 * SMS ayarları (Sms bölümü). Sağlayıcı Netgsm (REST v2, Basic auth); yalnızca yöneticinin telefon doğrulaması ve SMS ile şifre kurtarma kullanır.
 * - Enabled=false: gönderim yapılmaz, SmsSender hata fırlatır (çağıran "SMS gönderilemedi" der). Testler ve yerel geliştirme SMS ayarı olmadan çalışır.
 * - UserCode / Password: Netgsm panelinde oluşturulan API kullanıcısı; Password gizli değerdir (app_settings'te şifreli, appsettings'e yazılmaz).
 * - Header: Netgsm'de onaylı gönderici adı (msgheader).
 * - Netgsm Türkiye numaralarına gönderir; PhoneNumbers yalnızca +90 5XX cep numaralarını kabul eder.
 */
public sealed class SmsOptions
{
    public const string Section = "Sms";

    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "https://api.netgsm.com.tr/";
    public string UserCode { get; set; } = "";
    public string Password { get; set; } = "";
    public string Header { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 15;
}