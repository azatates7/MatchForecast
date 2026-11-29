using System.Globalization;
using System.Security.Claims;
using MatchForecast.Api.Options;
using MatchForecast.Api.Services.Redis;
using MatchForecast.Api.Services.Security;
using MatchForecast.Api.Services.Security.Guest;
using MatchForecast.Data.Seed;
using Microsoft.Extensions.Options;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Günlük maç analizi sınırı (Forecast:DailyMatchLimit, varsayılan 5).
 * - Sayılan şey farklı maçlardır, istek sayısı değil: aynı gün daha önce açılan bir maç tekrar açılabilir, hak düşmez.
 *   Tahmin önbellekte hazır olsa da (başka bir kullanıcı üretmiş olsa da) yeni bir maç hak düşürür; sınır kullanıcının gördüğü analiz sayısıdır (ileride premium üyelikte bu sayı rol bazında artırılabilir).
 * - Hak yalnızca analiz başarıyla dönünce düşer (Record); AI hatası veya bulunamayan maç kullanıcının hakkını yemez.
 *   Kontrol ile kayıt ayrı adımlar olduğu için aynı anda gönderilen istekler sınırı en fazla birkaç maç aşabilir; kullanıcı bazında önemsiz olduğundan atomik bir script yerine bu basit yol seçildi.
 * - Gün İstanbul saatine göredir; anahtar tarihi içerdiği için gece yarısı kendiliğinden sıfırlanır (eski anahtar 2 günde silinir).
 * - Muaf: Admin (her yetkiye örtük sahip), forecast.unlimited yetkisi olan roller ve misafir. Misafir zaten yalnızca bugünün
 *   Süper Lig maçlarını açabilir ve hesabı paylaşımlı olduğu için kullanıcı bazlı sayaç anlamsızdır.
 * - Redis'e ulaşılamazsa sınır uygulanmaz (kullanıcı engellenmez); AiPolicy hız sınırı yine geçerlidir.
 */
public sealed class ForecastDailyLimit(IRedisCacheService cache, IOptions<ForecastOptions> options)
{
    private static readonly TimeSpan KeyTtl = TimeSpan.FromDays(2);

    public int Limit => options.Value.DailyMatchLimit;

    public bool IsExempt(ClaimsPrincipal user) =>
        Limit <= 0
        || GuestAccess.IsGuest(user)
        || PermissionPolicy.HasPermission(user, PermissionKeys.ForecastUnlimited)
        || UserId(user) is null;

    // Maç açılabilir mi: muafsa, bugün zaten açılmışsa veya hak varsa true.
    public async Task<bool> CanOpenAsync(ClaimsPrincipal user, int fixtureId)
    {
        if (IsExempt(user)) return true;
        var info = await cache.SetInfoAsync(Key(user), Member(fixtureId));
        return info is null || info.Value.Contains || info.Value.Count < Limit;
    }

    // Başarılı analizden sonra çağrılır; maç bugünün listesine eklenir (zaten varsa değişiklik olmaz).
    public Task RecordAsync(ClaimsPrincipal user, int fixtureId) =>
        IsExempt(user) ? Task.CompletedTask : cache.SetAddAsync(Key(user), Member(fixtureId), KeyTtl);

    public static string KeyFor(string userId, DateOnly day) =>
        $"forecast:daily:{userId}:{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    private static string Key(ClaimsPrincipal user) => KeyFor(UserId(user)!, GuestAccess.Today);

    private static string Member(int fixtureId) => fixtureId.ToString(CultureInfo.InvariantCulture);

    private static string? UserId(ClaimsPrincipal user) => user.FindFirst("sub")?.Value;
}