namespace MatchForecast.Models.Response;

// Giriş yapmış kullanıcının ekranda gösterilecek bilgileri (üst bardaki ad, misafir kısıtları için roller).
// Permissions: token'daki etkin yetki anahtarları; frontend özellikleri bunlara göre gösterir/gizler.
// Email: üst barda adın altında gösterilir; misafirde ve e-postası olmayan hesapta null.
public sealed record MeResponse(string UserName, string? DisplayName, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions,
    string? Email = null);