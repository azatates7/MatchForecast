namespace MatchForecast.Data.Entity;

public sealed class User
{
    public int Id { get; set; }

    // Küçük harfe çevrilerek saklanır (UsersController); unique index büyük/küçük harf farkını yakalamadığı için.
    public string UserName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? DisplayName { get; set; }

    // Login adımında doldurulacak. Yalnızca harici sağlayıcıyla (Google/GitHub) giriş yapan kullanıcılarda boş kalır.
    public string? PasswordHash { get; set; }

    public bool EmailConfirmed { get; set; }

    // Varsayılan C# tarafında: bool için DB default'u verilseydi EF, false'u "değer girilmemiş" sayıp hep true yazardı.
    public bool IsActive { get; set; } = true;

    // Bu hesap döneminin açılış anı: yeniden kayıtta o ana çekilir. İlk kayıt anı FirstCreatedAt'te kalır (değişmez).
    public DateTime CreatedAt { get; set; }
    public DateTime FirstCreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    // Hesap silme yumuşaktır (MeController.Delete): satır kalır, giriş yapılamaz; aynı e-postayla yeniden kayıt hesabı geri açar (AuthService).
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }

    // Giriş kilitleme (AuthService): art arda hatalı şifre / doğrulama kodu sayısı ve kilidin bittiği an.
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEndAt { get; set; }

    // İki adımlı doğrulama (TOTP, TwoFactorService). Secret AES-GCM ile şifreli (AppSettings:EncryptionKey); kurulum onaylanana kadar Enabled false kalır. Kurtarma kodlarının yalnızca SHA-256 hash'leri tutulur (";" ile ayrılmış).
    // LastUsedStep: son kabul edilen 30 sn'lik adım; aynı kod ikinci kez kullanılamaz.
    public bool TwoFactorEnabled { get; set; }
    public string? TwoFactorSecret { get; set; }
    public string? TwoFactorRecoveryCodes { get; set; }
    public long? TwoFactorLastUsedStep { get; set; }

    // Yöneticinin kurtarma telefonu (PhoneVerificationService). Numara düz metin tutulmaz: Telephone, E.164 biçimindeki numaranın HMAC-SHA256 hash'idir (anahtar Jwt:SecretKey'den türetilir); geri çevrilemez.
    // TelephoneHint yalnızca maskeli gösterim içindir ("+90 5** *** ** 67"). Alanlar yalnızca SMS koduyla doğrulandıktan sonra yazılır; API'den silinmez (gerekirse DB'den).
    public string? Telephone { get; set; }
    public bool TelephoneVerified { get; set; }
    public string? TelephoneHint { get; set; }

    // Favori maç bildirim tercihleri (NotificationSettingsController). "Kapalı" olarak tutulur: varsayılan false = açık, yeni kolon mevcut kullanıcılarda da açık başlar (bool DB default'u gerekmez).
    public bool LineupNotificationsOff { get; set; }
    public bool KickoffNotificationsOff { get; set; }
    public bool GoalNotificationsOff { get; set; }
    public bool RedCardNotificationsOff { get; set; }
    public bool FullTimeNotificationsOff { get; set; }
    // Devre arası varsayılan kapalıdır; bu yüzden tersine "açık" olarak tutulur (varsayılan yine false).
    public bool HalfTimeNotificationsOn { get; set; }

    public List<UserRole> UserRoles { get; set; } = [];
    public List<UserGroup> UserGroups { get; set; } = [];
    public List<UserLogin> Logins { get; set; } = [];
    public List<RefreshToken> RefreshTokens { get; set; } = [];
    public List<PasswordResetToken> PasswordResetTokens { get; set; } = [];
    public List<UserFavoriteLeague> FavoriteLeagues { get; set; } = [];
    public List<MatchFavorite> FavoriteMatches { get; set; } = [];
    public List<UserPushSubscription> PushSubscriptions { get; set; } = [];
    public List<PhoneVerification> PhoneVerifications { get; set; } = [];
}