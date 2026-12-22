namespace MatchForecast.Models.Response;

// Frontend'lerin derleme zamanı ayarı gerektirmeden Google ve misafir butonlarını göstermesi için. Client ID gizli değildir.
// DefaultLang: dil seçilmemişse açılacak dil, isteğin geldiği ülkeye göre (CF-IPCountry: TR => tr, DE => de, diğer => en); ülke bilinmiyorsa null (tarayıcı dili). GuestLeague: misafirin göreceği lig ("Ülke / Lig"), giriş ekranındaki "Bugünün ... maçları" notu için.
public sealed record AuthConfigResponse(string? GoogleClientId, bool GuestLoginEnabled = false, string? DefaultLang = null, string? GuestLeague = null);