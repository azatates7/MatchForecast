namespace MatchForecast.Models.Response;

// Frontend'lerin derleme zamanı ayarı gerektirmeden Google ve misafir butonlarını göstermesi için. Client ID gizli değildir.
// Abroad: istek Türkiye dışından (CF-IPCountry); dil seçilmemişse varsayılan İngilizce olur. GuestLeague: misafirin göreceği lig ("Ülke / Lig"), giriş ekranındaki "Bugünün ... maçları" notu için.
public sealed record AuthConfigResponse(string? GoogleClientId, bool GuestLoginEnabled = false, bool Abroad = false, string? GuestLeague = null);