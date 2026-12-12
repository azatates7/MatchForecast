namespace MatchForecast.Models.Response;

// Giriş yapmış kullanıcının ekranda gösterilecek bilgileri (üst bardaki ad, misafir kısıtları için roller).
// Permissions: token'daki etkin yetki anahtarları; frontend özellikleri bunlara göre gösterir/gizler.
// Email: üst barda adın altında gösterilir; misafirde ve e-postası olmayan hesapta null.
// TwoFactorRequired: Admin rolü var ama 2FA kapalı; yönetim yetkileri 2FA açılana kadar verilmez (frontend kurulum ekranı gösterir).
// GuestLeague: misafirin görebileceği lig ("Turkey / Süper Lig", Türkiye dışından "England / Premier League"); misafir değilse null.
public sealed record MeResponse(string UserName, string? DisplayName, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions,
    string? Email = null, bool TwoFactorRequired = false, string? GuestLeague = null, DateTime? CreatedAt = null, DateTime? FirstCreatedAt = null);