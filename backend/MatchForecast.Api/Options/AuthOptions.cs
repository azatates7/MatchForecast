namespace MatchForecast.Api.Options;

public sealed class AuthOptions
{
    public const string Section = "Auth";

    // Google Cloud Console > APIs & Services > Credentials > OAuth client ID (Web application). Boşsa Google girişi kapalıdır.
    public string GoogleClientId { get; set; } = "";

    // Şifre sıfırlama e-postasındaki bağlantının adresi; sonuna ?resetToken=... eklenir. İstekten (Origin) değil ayardan alınır: aksi halde saldırgan, kurbana kendi sitesine giden ve token'ı ele geçiren bir bağlantı gönderttirebilirdi.
    public string PasswordResetUrl { get; set; } = "http://localhost:4200/"; // Angular url

    public int PasswordResetTokenMinutes { get; set; } = 30;

    // Kayıtta e-postaya gönderilen 6 haneli kodun geçerlilik süresi; kod girilmezse hesap açılmaz.
    public int RegistrationCodeMinutes { get; set; } = 3;

    // Kullanıcı adı bazında giriş kilitleme: art arda MaxFailedLoginAttempts hatalı şifre veya doğrulama kodu => LockoutMinutes boyunca giriş yapılamaz. 0 = kapalı. Başarılı girişte sayaç sıfırlanır.
    public int MaxFailedLoginAttempts { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;

    // İki adımlı doğrulama: authenticator uygulamasında görünen ad ve şifre adımından sonra kod girmek için süre. Ad dile göre değişmez (uygulama kurulumdaki adı saklar); değişiklik yalnızca yeni kurulumlara yansır.
    public string TwoFactorIssuer { get; set; } = "MatchForecast";
    public int TwoFactorChallengeMinutes { get; set; } = 1;

    // SMS doğrulama kodu (yöneticinin telefonunu ekleme / değiştirme ve SMS ile şifre kurtarma): geçerlilik süresi ve aynı amaçla yeni kod istemeden önce beklenecek süre (SMS bombalamasına ve maliyete karşı).
    public int PhoneCodeMinutes { get; set; } = 5;
    public int PhoneCodeResendSeconds { get; set; } = 60;
}